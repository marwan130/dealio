#!/usr/bin/env python3
"""Measure natural-language search through the live Dealio API.

The catalog comes from eval/search/catalog.jsonl, seeded with
seed_catalog.py. Every query is sent twice: once cold (the parse and the query
embedding may reach Gemini) and once warm (both should come from Redis), so
the report separates first-search latency from steady-state latency.

    python eval/search/seed_catalog.py --apply
    python eval/search/evaluate.py
    python eval/search/seed_catalog.py --clean

Writes eval/search/results.json and prints the tables used in the README.
"""

from __future__ import annotations

import argparse
import http.client
import json
import math
import os
import statistics
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

HERE = Path(__file__).resolve().parent
CATALOG = HERE / "catalog.jsonl"
QUERIES = HERE / "queries.jsonl"
OUT = HERE / "results.json"

NAMESPACE = uuid.NAMESPACE_URL
THROTTLED = {"count": 0}


def product_uuid(catalog_id: str) -> str:
    return str(uuid.uuid5(NAMESPACE, f"dealio-eval-product:{catalog_id}"))


def load_jsonl(path: Path) -> list[dict]:
    return [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines() if line.strip()]


def get_json(url: str, attempts: int = 4) -> dict:
    for attempt in range(attempts):
        try:
            with urllib.request.urlopen(url, timeout=60) as response:
                return json.loads(response.read().decode("utf-8"))
        except urllib.error.HTTPError as error:
            if error.code == 429:
                THROTTLED["count"] += 1
            if error.code != 429 and error.code < 500:
                message = error.read().decode("utf-8", errors="replace")[:400]
                raise RuntimeError(f"HTTP {error.code}: {message}") from error
            if attempt == attempts - 1:
                raise
            time.sleep(2 * (attempt + 1))
        except urllib.error.URLError:
            if attempt == attempts - 1:
                raise
            time.sleep(2 * (attempt + 1))
    raise RuntimeError("request failed")


class Api:
    """Keep-alive client.

    urllib opens a new TCP connection per request; on Windows that adds a
    couple of seconds of resolver noise to every measurement, which would sit
    in front of the number this script exists to report. One persistent
    connection removes it.
    """

    def __init__(self, base: str):
        parts = urllib.parse.urlsplit(base)
        self.host = parts.hostname or "127.0.0.1"
        self.port = parts.port or 80
        self.conn: http.client.HTTPConnection | None = None

    def get(self, path: str, attempts: int = 4) -> dict:
        for attempt in range(attempts):
            try:
                if self.conn is None:
                    self.conn = http.client.HTTPConnection(self.host, self.port, timeout=60)
                self.conn.request("GET", path)
                response = self.conn.getresponse()
                body = response.read()
                if response.status == 429:
                    THROTTLED["count"] += 1
                    self.reset()
                    if attempt == attempts - 1:
                        raise RuntimeError("throttled")
                    time.sleep(2 * (attempt + 1))
                    continue
                if response.status >= 500:
                    self.reset()
                    if attempt == attempts - 1:
                        raise RuntimeError(f"HTTP {response.status}")
                    time.sleep(2 * (attempt + 1))
                    continue
                if response.status >= 400:
                    raise RuntimeError(f"HTTP {response.status}: {body[:400]!r}")
                return json.loads(body.decode("utf-8"))
            except (http.client.HTTPException, OSError):
                self.reset()
                if attempt == attempts - 1:
                    raise
                time.sleep(0.5 * (attempt + 1))
        raise RuntimeError("request failed")

    def reset(self) -> None:
        if self.conn is not None:
            try:
                self.conn.close()
            except Exception:  # noqa: BLE001 - closing a broken socket
                pass
            self.conn = None


def percentile(values: list[float], p: float) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    index = min(len(ordered) - 1, max(0, math.ceil(p / 100 * len(ordered)) - 1))
    return ordered[index]


def grade(query: dict, content: list[dict], uuid_to_id: dict[str, str]) -> dict:
    returned = [uuid_to_id.get(item.get("productId") or "", "?") for item in content]
    expected = set(query["expect"])
    top5 = returned[:5]
    matches5 = [product_id for product_id in top5 if product_id in expected]

    rank = None
    for index, product_id in enumerate(returned):
        if product_id in expected:
            rank = index + 1
            break

    return {
        "id": query["id"],
        "query": query["query"],
        "returned": returned,
        "top1": bool(returned[:1]) and returned[0] in expected,
        "hit5": bool(matches5),
        "precision5": round(len(matches5) / max(1, min(5, len(returned))), 4),
        "recall5": round(len(matches5) / max(1, len(expected)), 4),
        "mrr": round(1 / rank, 4) if rank else 0.0,
    }


def parse_accuracy(query: dict, filters: dict) -> dict[str, bool]:
    expected = query.get("expectFilters") or {}
    results: dict[str, bool] = {}
    for field, value in expected.items():
        actual = filters.get(field)
        if field in ("minPrice", "maxPrice"):
            results[field] = actual is not None and abs(float(actual) - float(value)) < 0.01
        else:
            results[field] = actual is not None and str(actual).lower() == str(value).lower()
    return results


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--api", default=os.environ.get("DEALIO_API", "http://127.0.0.1:5001"))
    parser.add_argument("--limit", type=int, default=10)
    parser.add_argument("--out", type=Path, default=OUT)
    parser.add_argument("--skip-warm", action="store_true")
    parser.add_argument("--warm-delay", type=float, default=1.2,
                        help="pause before each warm request so the endpoint's rate limiter is not the thing being measured")
    args = parser.parse_args(argv)

    catalog = load_jsonl(CATALOG)
    queries = load_jsonl(QUERIES)
    if len(queries) < 30:
        raise SystemExit(f"need at least 30 queries, found {len(queries)}")

    uuid_to_id = {product_uuid(item["id"]).lower(): item["id"] for item in catalog}
    api = Api(args.api)

    def run(query: dict) -> dict:
        params = urllib.parse.urlencode({"q": query["query"], "limit": args.limit})
        started = time.perf_counter()
        payload = api.get(f"/v1/products/natural-search?{params}")
        wall_ms = (time.perf_counter() - started) * 1000
        data = payload.get("data") or payload
        return {"data": data, "wall_ms": round(wall_ms, 1)}

    cold: list[dict] = []
    warm: dict[str, dict] = {}
    for index, query in enumerate(queries, 1):
        result = run(query)
        cold.append(result)
        print(
            f"[{index}/{len(queries)}] {query['id']} parser={result['data'].get('parser')} "
            f"parse={result['data'].get('parseMs')}ms wall={result['wall_ms']}ms "
            f"returned={len(result['data'].get('content') or [])}"
        )
        if not args.skip_warm:
            time.sleep(max(0.0, args.warm_delay))
            warm[query["id"]] = run(query)

    rows = []
    field_hits: dict[str, int] = {}
    field_totals: dict[str, int] = {}
    exact_parses = 0
    queries_with_filters = 0

    for query, result in zip(queries, cold):
        data = result["data"]
        filters = data.get("filters") or {}
        row = grade(query, data.get("content") or [], uuid_to_id)
        checks = parse_accuracy(query, filters)
        if checks:
            queries_with_filters += 1
            if all(checks.values()):
                exact_parses += 1
            for field, ok in checks.items():
                field_totals[field] = field_totals.get(field, 0) + 1
                field_hits[field] = field_hits.get(field, 0) + int(ok)
        rows.append({
            **row,
            "parser": data.get("parser"),
            "source": data.get("source"),
            "relaxed": data.get("relaxed"),
            "filters": filters,
            "filter_checks": checks,
            "cold_ms": result["wall_ms"],
            "warm_ms": warm.get(query["id"], {}).get("wall_ms"),
            "cold_took_ms": data.get("tookMs"),
            "parse_ms": data.get("parseMs"),
            "embedding_ms": data.get("embeddingMs"),
            "retrieval_ms": data.get("retrievalMs"),
        })

    total = len(rows)
    summary = {
        "queries": total,
        "top1_accuracy": round(sum(row["top1"] for row in rows) / total, 4),
        "hit_at_5": round(sum(row["hit5"] for row in rows) / total, 4),
        "precision_at_5": round(sum(row["precision5"] for row in rows) / total, 4),
        "recall_at_5": round(sum(row["recall5"] for row in rows) / total, 4),
        "mrr": round(sum(row["mrr"] for row in rows) / total, 4),
        "filter_field_accuracy": {
            field: round(field_hits[field] / field_totals[field], 4) for field in sorted(field_totals)
        },
        "all_filters_exact": round(exact_parses / max(1, queries_with_filters), 4),
        "queries_with_expected_filters": queries_with_filters,
        "parser_mix": {
            name: sum(1 for row in rows if row["parser"] == name)
            for name in sorted({row["parser"] for row in rows})
        },
        "source_mix": {
            name: sum(1 for row in rows if row["source"] == name)
            for name in sorted({row["source"] for row in rows})
        },
        "relaxed_queries": sum(1 for row in rows if row["relaxed"]),
        "client_throttled_responses": THROTTLED["count"],
    }

    latencies = {
        "cold_wall_ms": {
            "p50": round(statistics.median([row["cold_ms"] for row in rows]), 1),
            "p95": round(percentile([row["cold_ms"] for row in rows], 95), 1),
        },
        "retrieval_ms": {
            "p50": round(statistics.median([row["retrieval_ms"] or 0 for row in rows]), 1),
            "p95": round(percentile([row["retrieval_ms"] or 0 for row in rows], 95), 1),
        },
    }
    if warm:
        warm_values = [row["warm_ms"] for row in rows if row.get("warm_ms") is not None]
        latencies["warm_wall_ms"] = {
            "p50": round(statistics.median(warm_values), 1) if warm_values else 0.0,
            "p95": round(percentile(warm_values, 95), 1),
        }

    report = {
        "generated_at_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "api": args.api,
        "limit": args.limit,
        "summary": summary,
        "latency": latencies,
        "queries": rows,
    }
    args.out.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    print("\n| Query | Parser | Top-1 | Hit@5 | P@5 | R@5 | Cold ms |")
    print("| --- | --- | --- | --- | --- | --- | --- |")
    for row in rows:
        print(
            f"| {row['query']} | {row['parser']} | {'yes' if row['top1'] else 'no'} "
            f"| {'yes' if row['hit5'] else 'no'} | {row['precision5']:.2f} "
            f"| {row['recall5']:.2f} | {row['cold_ms']:.0f} |"
        )
    print("\nSummary")
    for key, value in summary.items():
        print(f"  {key}: {value}")
    for key, value in latencies.items():
        print(f"  {key}: {value}")
    print(f"Wrote {args.out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
