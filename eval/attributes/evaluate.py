#!/usr/bin/env python3
"""Measure title attribute extraction through the live Dealio API.

Prerequisites:
    docker compose ... up -d api
    export DEALIO_API=http://localhost:5001

Usage:
    python eval/attributes/evaluate.py

The script calls POST /v1/products/attributes/parse once per title, caches
raw responses under eval/attributes/.raw.jsonl (so a rerun is cheap), and
writes results.json plus the table used in the README.
"""

from __future__ import annotations

import argparse
import json
import math
import os
import re
import statistics
import time
import urllib.error
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEFAULT_TITLES = HERE / "titles.jsonl"
DEFAULT_RAW = HERE / ".raw.jsonl"
DEFAULT_OUT = HERE / "results.json"

# Published list prices used only for the cost estimate. The script labels the
# number as an estimate because provider pricing changes.
INPUT_USD_PER_MILLION = 0.10
OUTPUT_USD_PER_MILLION = 0.40

FIELDS = ("brand", "storage", "color", "condition")


def load_records(path: Path) -> list[dict]:
    records = []
    for line_number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        line = line.strip()
        if not line:
            continue
        record = json.loads(line)
        if not record.get("title"):
            raise ValueError(f"{path}:{line_number} missing title")
        records.append(record)
    if len(records) < 50:
        raise ValueError(f"need at least 50 titles, found {len(records)}")
    return records


def normalise(value: str | None) -> str | None:
    if value is None:
        return None
    cleaned = re.sub(r"[^a-z0-9]+", " ", str(value).lower())
    cleaned = re.sub(r"\s+", " ", cleaned).strip()
    cleaned = re.sub(r"(\d+)\s+(gb|tb)\b", r"\1\2", cleaned)
    cleaned = cleaned.replace("grey", "gray")
    return cleaned or None


def tokens(value: str | None) -> set[str]:
    normalised = normalise(value)
    return set(normalised.split()) if normalised else set()


def model_token_f1(expected: str | None, predicted: str | None) -> float:
    expected_tokens = tokens(expected)
    predicted_tokens = tokens(predicted)
    if not expected_tokens and not predicted_tokens:
        return 1.0
    if not expected_tokens or not predicted_tokens:
        return 0.0
    overlap = len(expected_tokens & predicted_tokens)
    precision = overlap / len(predicted_tokens)
    recall = overlap / len(expected_tokens)
    return 2 * precision * recall / (precision + recall) if precision + recall else 0.0


def post_json(url: str, payload: dict, attempts: int = 5) -> dict:
    body = json.dumps(payload).encode("utf-8")
    for attempt in range(attempts):
        request = urllib.request.Request(
            url,
            data=body,
            headers={"Content-Type": "application/json"},
            method="POST",
        )
        try:
            with urllib.request.urlopen(request, timeout=45) as response:
                return json.loads(response.read().decode("utf-8"))
        except urllib.error.HTTPError as error:
            message = error.read().decode("utf-8", errors="replace")[:400]
            if error.code != 429 and error.code < 500:
                raise RuntimeError(f"HTTP {error.code}: {message}") from error
            if attempt == attempts - 1:
                raise RuntimeError(f"HTTP {error.code}: {message}") from error
            time.sleep(min(30, 2 * (attempt + 1)))
        except urllib.error.URLError as error:
            if attempt == attempts - 1:
                raise
            time.sleep(min(10, 2 * (attempt + 1)))
    raise RuntimeError("request failed")


def unwrap(payload: dict) -> dict:
    # The API wraps responses in {success, data, message}. Accept either the
    # wrapped or the bare shape so this stays usable if the envelope changes.
    if isinstance(payload.get("data"), dict):
        return payload["data"]
    return payload


def load_raw(path: Path) -> dict[str, dict]:
    raw: dict[str, dict] = {}
    if not path.exists():
        return raw
    for line in path.read_text(encoding="utf-8").splitlines():
        if not line.strip():
            continue
        item = json.loads(line)
        raw[item["id"]] = item
    return raw


def percentile(values: list[float], p: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    index = min(len(ordered) - 1, max(0, math.ceil(p / 100 * len(ordered)) - 1))
    return ordered[index]


def evaluate(records: list[dict], predictions: dict[str, dict]) -> dict:
    field_hits = {field: 0 for field in FIELDS}
    model_exact = 0
    model_f1_total = 0.0
    latencies: list[float] = []
    prompt_tokens = 0
    completion_tokens = 0
    cache_hits = 0
    missing = 0
    per_field_errors: dict[str, list[dict]] = {field: [] for field in FIELDS}

    for record in records:
        prediction = predictions.get(record["id"])
        if prediction is None:
            missing += 1
            continue

        for field in FIELDS:
            expected = normalise(record.get(field))
            actual = normalise(prediction.get(field))
            if expected == actual:
                field_hits[field] += 1
            else:
                per_field_errors[field].append(
                    {"id": record["id"], "expected": expected, "actual": actual}
                )

        if normalise(record.get("model")) == normalise(prediction.get("model")):
            model_exact += 1
        model_f1_total += model_token_f1(record.get("model"), prediction.get("model"))

        latencies.append(float(prediction.get("latencyMs") or 0))
        prompt_tokens += int(prediction.get("promptTokens") or 0)
        completion_tokens += int(prediction.get("completionTokens") or 0)
        if prediction.get("cached"):
            cache_hits += 1

    total = max(1, len(records))
    field_accuracy = {field: round(field_hits[field] / total, 4) for field in FIELDS}
    categorical = round(sum(field_hits.values()) / (total * len(FIELDS)), 4)
    estimated_cost_per_1000 = round(
        (prompt_tokens / total * INPUT_USD_PER_MILLION
         + completion_tokens / total * OUTPUT_USD_PER_MILLION) / 1_000_000 * 1000,
        6,
    )

    return {
        "titles": len(records),
        "evaluated": len(records) - missing,
        "missing": missing,
        "field_accuracy": field_accuracy,
        "categorical_accuracy": categorical,
        "model_exact_accuracy": round(model_exact / total, 4),
        "model_token_f1": round(model_f1_total / total, 4),
        "latency_ms": {
            "p50": round(statistics.median(latencies), 1) if latencies else 0,
            "p95": round(percentile(latencies, 95), 1),
            "mean": round(statistics.mean(latencies), 1) if latencies else 0,
        },
        "tokens": {
            "prompt_total": prompt_tokens,
            "completion_total": completion_tokens,
            "prompt_mean": round(prompt_tokens / total, 1),
            "completion_mean": round(completion_tokens / total, 1),
        },
        "estimated_cost_usd_per_1000": estimated_cost_per_1000,
        "cache_hit_rate": round(cache_hits / total, 4),
        "per_field_errors": {field: errors[:8] for field, errors in per_field_errors.items()},
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--titles", type=Path, default=DEFAULT_TITLES)
    parser.add_argument("--raw", type=Path, default=DEFAULT_RAW)
    parser.add_argument("--out", type=Path, default=DEFAULT_OUT)
    parser.add_argument("--api", default=os.environ.get("DEALIO_API", "http://localhost:5001"))
    parser.add_argument("--throttle", type=float, default=4.0)
    parser.add_argument("--no-cache", action="store_true")
    args = parser.parse_args(argv)

    records = load_records(args.titles)
    raw = {} if args.no_cache else load_raw(args.raw)
    endpoint = f"{args.api.rstrip('/')}/v1/products/attributes/parse"

    for index, record in enumerate(records, 1):
        if record["id"] in raw:
            continue
        try:
            payload = unwrap(post_json(endpoint, {"title": record["title"]}))
        except Exception as error:  # noqa: BLE001 - report and continue
            print(f"[{index}/{len(records)}] {record['id']} FAILED: {error}")
            continue

        item = {"id": record["id"], **payload}
        raw[record["id"]] = item
        args.raw.write_text(
            "".join(json.dumps(raw[key], ensure_ascii=False) + "\n" for key in raw),
            encoding="utf-8",
        )
        print(
            f"[{index}/{len(records)}] {record['id']} source={item.get('source')} "
            f"latency={item.get('latencyMs')}ms cached={item.get('cached')}"
        )
        if index < len(records) and not item.get("cached") and args.throttle > 0:
            time.sleep(args.throttle)

    report = {
        "generated_at_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "api": args.api,
        "cost_estimate": {
            "input_usd_per_million_tokens": INPUT_USD_PER_MILLION,
            "output_usd_per_million_tokens": OUTPUT_USD_PER_MILLION,
            "note": "estimated from measured tokens at published list prices",
        },
        **evaluate(records, raw),
    }
    args.out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    print("\n| Field | Accuracy |")
    print("| --- | --- |")
    for field, value in report["field_accuracy"].items():
        print(f"| {field} | {value:.3f} |")
    print(f"| model (exact) | {report['model_exact_accuracy']:.3f} |")
    print(f"| model (token F1) | {report['model_token_f1']:.3f} |")
    print(f"\nCategorical accuracy: {report['categorical_accuracy']:.3f}")
    print(f"Latency p50/p95: {report['latency_ms']['p50']}/{report['latency_ms']['p95']} ms")
    print(f"Estimated cost / 1000 titles: ${report['estimated_cost_usd_per_1000']:.4f}")
    print(f"Wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
