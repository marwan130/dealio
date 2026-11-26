#!/usr/bin/env python3
"""Measure semantic product matching on the hand-labeled pair set.

Usage:
    export GEMINI_API_KEY=...
    python eval/matching/evaluate.py

The script embeds every title once (cached under eval/matching/.cache), scores
all pairs by cosine similarity, and sweeps thresholds. It writes results.json
next to the pair file and prints the table that goes into the README.

Only the Python standard library is used so this runs anywhere.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import math
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
from pathlib import Path

HERE = Path(__file__).resolve().parent
DEFAULT_PAIRS = HERE / "pairs.jsonl"
DEFAULT_CACHE = HERE / ".cache"


def load_pairs(path: Path) -> list[dict]:
    pairs = []
    for line_number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), 1):
        line = line.strip()
        if not line:
            continue
        record = json.loads(line)
        if record.get("label") not in (0, 1):
            raise ValueError(f"{path}:{line_number} label must be 0 or 1")
        if not record.get("title_a") or not record.get("title_b"):
            raise ValueError(f"{path}:{line_number} needs title_a and title_b")
        pairs.append(record)
    return pairs


def cosine(a: list[float], b: list[float]) -> float:
    dot = sum(x * y for x, y in zip(a, b))
    norm_a = math.sqrt(sum(x * x for x in a))
    norm_b = math.sqrt(sum(y * y for y in b))
    if norm_a == 0 or norm_b == 0:
        return 0.0
    return dot / (norm_a * norm_b)


def metrics(labels: list[int], scores: list[float], threshold: float) -> dict:
    tp = fp = tn = fn = 0
    for label, score in zip(labels, scores):
        predicted = score >= threshold
        if predicted and label == 1:
            tp += 1
        elif predicted and label == 0:
            fp += 1
        elif not predicted and label == 0:
            tn += 1
        else:
            fn += 1

    precision = tp / (tp + fp) if tp + fp else 0.0
    recall = tp / (tp + fn) if tp + fn else 0.0
    f1 = 2 * precision * recall / (precision + recall) if precision + recall else 0.0
    accuracy = (tp + tn) / max(1, len(labels))
    return {
        "threshold": round(threshold, 4),
        "tp": tp,
        "fp": fp,
        "tn": tn,
        "fn": fn,
        "precision": round(precision, 4),
        "recall": round(recall, 4),
        "f1": round(f1, 4),
        "accuracy": round(accuracy, 4),
    }


def sweep(labels: list[int], scores: list[float], start: float, stop: float, step: float) -> list[dict]:
    rows = []
    value = start
    while value <= stop + 1e-9:
        rows.append(metrics(labels, scores, value))
        value = round(value + step, 4)
    return rows


def best_row(rows: list[dict]) -> dict:
    # F1 first, precision as the tie-break: a false merge is worse than a
    # missed merge because it corrupts the price series of an existing product.
    return max(rows, key=lambda row: (row["f1"], row["precision"], row["threshold"]))


# --- deterministic spec guard -------------------------------------------------
# Embeddings cluster by brand and product family, so "iPhone 15 256GB" and
# "iPhone 15 512GB" sit almost on top of each other. A cosine threshold alone
# can't separate them without also dropping real matches. The guard rejects a
# pair when the titles disagree on a hard, checkable fact: capacity, model
# number, platform, or a model qualifier (Pro/Plus/Ultra/FE/...).
ROMAN = {"ii": "2", "iii": "3", "iv": "4", "vi": "6"}
QUALIFIERS = {
    "pro", "max", "plus", "ultra", "lite", "mini", "air", "fe", "se", "edge",
    "slim", "mate", "oled", "submarine", "signature", "master", "anywhere",
}
PLATFORMS = {"i3", "i5", "i7", "i9", "ryzen", "intel", "amd", "snapdragon", "exynos", "dimensity", "mediatek"}
UNIT_RE = re.compile(r"^(\d+(?:\.\d+)?)(tb|gb|mb|ml|kg|mah|hz|mm|cm|inch|l|w|pack)$")
SUFFIX_RE = re.compile(r"^(\d+(?:\.\d+)?)([a-z]+)$")
ORDINALS = {"st", "nd", "rd", "th"}


def _prepare(text: str) -> str:
    value = text.lower().replace("\u2019", "'").replace('"', " inch ")
    for roman, digit in ROMAN.items():
        value = re.sub(rf"\b{roman}\b", digit, value)
    value = re.sub(r"(\d+)\s*-?\s*pack\b", r"\1pack", value)
    value = re.sub(r"(\d+(?:\.\d+)?)\s*(inches|inch|tb|gb|mb|ml|kg|mah|hz|mm|cm|l|w)\b", r"\1\2", value)
    value = value.replace("inches", "inch")
    return value


def _tokens(text: str) -> list[str]:
    return re.findall(r"[a-z0-9]+(?:\.[0-9]+)?\+?", _prepare(text))


def _features(text: str) -> dict:
    tokens = _tokens(text)
    capacities: dict[str, set[str]] = {}
    pure: set[str] = set()
    letter_number: set[str] = set()
    words: set[str] = set()
    platform: set[str] = set()

    for token in tokens:
        match = UNIT_RE.match(token)
        if match:
            value, unit = match.group(1), match.group(2)
            if unit == "gb" and float(value) <= 64:
                capacities.setdefault("ram", set()).add(value)
            elif unit == "gb" or unit == "tb":
                capacities.setdefault("storage", set()).add(f"{value}{unit}")
            else:
                capacities.setdefault(unit, set()).add(value)
            continue

        stripped = token.rstrip("+")
        if stripped.isdigit() and not re.fullmatch(r"20[2-3]\d", stripped):
            pure.add(stripped)
        elif any(ch.isdigit() for ch in stripped) and any(ch.isalpha() for ch in stripped):
            letter_number.add(stripped)
        else:
            words.add(stripped)

        if stripped in QUALIFIERS:
            words.add(stripped)
        if stripped in PLATFORMS:
            platform.add(stripped)

    return {
        "capacities": capacities,
        "pure": pure,
        "letter_number": letter_number,
        "words": words,
        "platform": platform,
    }


def _skeleton(token: str) -> tuple[str, str]:
    letters = "".join(ch for ch in token if ch.isalpha())
    digits = "".join(ch for ch in token if ch.isdigit())
    return letters, digits


def spec_conflict(title_a: str, title_b: str) -> bool:
    a = _features(title_a)
    b = _features(title_b)

    for unit in set(a["capacities"]) & set(b["capacities"]):
        if a["capacities"][unit] != b["capacities"][unit]:
            return True

    if a["pure"] and b["pure"] and not (a["pure"] <= b["pure"] or b["pure"] <= a["pure"]):
        return True

    for left in a["letter_number"]:
        left_letters, left_digits = _skeleton(left)
        for right in b["letter_number"]:
            right_letters, right_digits = _skeleton(right)
            if left_letters and left_letters == right_letters and left_digits != right_digits:
                return True

    for token in a["letter_number"] | b["letter_number"]:
        suffix = SUFFIX_RE.match(token)
        if suffix and suffix.group(2) not in ORDINALS:
            number = suffix.group(1)
            other = b["pure"] if token in a["letter_number"] else a["pure"]
            if number in other:
                return True

    if a["platform"] and b["platform"] and not (a["platform"] & b["platform"]):
        return True

    qualifier_a = a["words"] & QUALIFIERS
    qualifier_b = b["words"] & QUALIFIERS
    if qualifier_a != qualifier_b:
        return True
    if ("without" in a["words"]) != ("without" in b["words"]):
        return True

    return False


def _normalise(text: str) -> str:
    return " ".join(
        "".join(c if c.isalnum() else " " for c in text.lower()).split()
    )


def embed_local(texts: list[str], dimensions: int) -> list[list[float]]:
    """Deterministic offline embedding used for tests and dry runs."""
    vectors = []
    for text in texts:
        vector = [0.0] * dimensions
        tokens = _normalise(text).split()
        features = tokens + [f"{a}_{b}" for a, b in zip(tokens, tokens[1:])]
        for feature in features:
            digest = hashlib.sha256(feature.encode("utf-8")).digest()
            index = int.from_bytes(digest[:4], "big") % dimensions
            sign = 1.0 if digest[4] & 1 else -1.0
            vector[index] += sign
        norm = math.sqrt(sum(value * value for value in vector)) or 1.0
        vectors.append([value / norm for value in vector])
    return vectors


def _post_json(url: str, payload: dict, attempts: int = 6) -> dict:
    body = json.dumps(payload).encode("utf-8")
    for attempt in range(attempts):
        request = urllib.request.Request(
            url,
            data=body,
            headers={"Content-Type": "application/json"},
            method="POST",
        )
        try:
            with urllib.request.urlopen(request, timeout=90) as response:
                return json.loads(response.read().decode("utf-8"))
        except urllib.error.HTTPError as error:
            if error.code not in (429, 500, 502, 503, 504) or attempt == attempts - 1:
                message = error.read().decode("utf-8", errors="replace")[:400]
                raise RuntimeError(f"embedding request failed: HTTP {error.code} {message}") from error
            # Gemini's free embedding quota is a short rolling window; a
            # one-minute backoff is what actually clears a 429.
            time.sleep(min(70, 15 * (attempt + 1)))
        except urllib.error.URLError:
            if attempt == attempts - 1:
                raise
            time.sleep(min(70, 10 * (attempt + 1)))
    raise RuntimeError("embedding request failed")


def embed_gemini(texts: list[str], model: str, dimensions: int, api_key: str, batch_size: int = 64) -> list[list[float]]:
    url = (
        f"https://generativelanguage.googleapis.com/v1beta/models/{model}:batchEmbedContents"
        f"?key={urllib.parse.quote(api_key)}"
    )
    vectors: list[list[float]] = []
    for offset in range(0, len(texts), batch_size):
        batch = texts[offset:offset + batch_size]
        payload = {
            "requests": [
                {
                    "model": f"models/{model}",
                    "content": {"parts": [{"text": text}]},
                    "outputDimensionality": dimensions,
                }
                for text in batch
            ]
        }
        response = _post_json(url, payload)
        embeddings = response.get("embeddings") or []
        if len(embeddings) != len(batch):
            raise RuntimeError(f"expected {len(batch)} embeddings, got {len(embeddings)}")
        vectors.extend(embedding["values"] for embedding in embeddings)
        print(f"  embedded {len(vectors)}/{len(texts)}", file=sys.stderr)
    return vectors


def cached_embeddings(
    texts: list[str],
    cache_path: Path,
    provider: str,
    model: str,
    dimensions: int,
    api_key: str | None,
    batch_size: int = 32,
    throttle_seconds: float = 25.0,
) -> list[list[float]]:
    cache_path.parent.mkdir(parents=True, exist_ok=True)
    cache = json.loads(cache_path.read_text(encoding="utf-8")) if cache_path.exists() else {}
    missing = [text for text in texts if text not in cache]
    for offset in range(0, len(missing), batch_size):
        batch = missing[offset:offset + batch_size]
        if provider == "gemini":
            if not api_key:
                raise SystemExit("GEMINI_API_KEY is required for --provider gemini")
            fresh = embed_gemini(batch, model, dimensions, api_key, batch_size)
        else:
            fresh = embed_local(batch, dimensions)
        cache.update(zip(batch, fresh))
        # Persist after every batch so a quota stumble never loses work.
        cache_path.write_text(json.dumps(cache), encoding="utf-8")
        if offset + batch_size < len(missing) and throttle_seconds > 0:
            time.sleep(throttle_seconds)
    return [cache[text] for text in texts]


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--pairs", type=Path, default=DEFAULT_PAIRS)
    parser.add_argument("--provider", choices=["gemini", "local"], default="gemini")
    parser.add_argument("--model", default=os.environ.get("GEMINI_EMBEDDING_MODEL", "gemini-embedding-001"))
    parser.add_argument("--dimensions", type=int, default=768)
    parser.add_argument("--start", type=float, default=0.50)
    parser.add_argument("--stop", type=float, default=0.95)
    parser.add_argument("--step", type=float, default=0.005)
    parser.add_argument("--out", type=Path, default=None)
    parser.add_argument("--batch-size", type=int, default=32)
    parser.add_argument("--throttle", type=float, default=25.0)
    args = parser.parse_args(argv)

    pairs = load_pairs(args.pairs)
    if len(pairs) < 100:
        raise SystemExit(f"need at least 100 labeled pairs, found {len(pairs)}")

    titles = sorted({pair["title_a"] for pair in pairs} | {pair["title_b"] for pair in pairs})
    cache_name = f"{args.provider}-{args.model}-{args.dimensions}.json"
    vectors = cached_embeddings(
        titles,
        DEFAULT_CACHE / cache_name,
        args.provider,
        args.model,
        args.dimensions,
        os.environ.get("GEMINI_API_KEY") or os.environ.get("EMBEDDINGS_API_KEY"),
        args.batch_size,
        args.throttle,
    )
    by_title = dict(zip(titles, vectors))

    labels = [pair["label"] for pair in pairs]
    scores = [cosine(by_title[pair["title_a"]], by_title[pair["title_b"]]) for pair in pairs]
    conflicts = [spec_conflict(pair["title_a"], pair["title_b"]) for pair in pairs]
    # A conflicting spec is a hard no: zero the score so no threshold can
    # accept it. The raw cosine is kept in the report for comparison.
    hybrid_scores = [0.0 if conflict else score for score, conflict in zip(scores, conflicts)]

    vector_rows = sweep(labels, scores, args.start, args.stop, args.step)
    hybrid_rows = sweep(labels, hybrid_scores, args.start, args.stop, args.step)
    vector_best = best_row(vector_rows)
    best = best_row(hybrid_rows)
    positives = sum(labels)
    negatives = len(labels) - positives

    report = {
        "provider": args.provider,
        "model": args.model,
        "dimensions": args.dimensions,
        "pairs": len(pairs),
        "positives": positives,
        "negatives": negatives,
        "generated_at_utc": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime()),
        "best_threshold": best["threshold"],
        "best_metrics": best,
        "spec_guard": {
            "rejected_pairs": sum(conflicts),
            "rejected_positives": sum(1 for c, l in zip(conflicts, labels) if c and l == 1),
            "rejected_negatives": sum(1 for c, l in zip(conflicts, labels) if c and l == 0),
            "all_thresholds": hybrid_rows,
            "best": best,
        },
        "vector_only": {
            "all_thresholds": vector_rows,
            "best": vector_best,
        },
        "all_thresholds": hybrid_rows,
        "similarity_summary": {
            "positive_mean": round(sum(s for s, l in zip(scores, labels) if l == 1) / positives, 4),
            "negative_mean": round(sum(s for s, l in zip(scores, labels) if l == 0) / negatives, 4),
        },
    }

    output = args.out or args.pairs.parent / "results.json"
    output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    print(f"\n{len(pairs)} pairs ({positives} match, {negatives} no match), {args.provider}/{args.model}\n")
    print(f"Spec guard rejected {sum(conflicts)} pair(s): "
          f"{report['spec_guard']['rejected_positives']} true match(es), "
          f"{report['spec_guard']['rejected_negatives']} true non-match(es).\n")
    print("| Threshold | Precision | Recall | F1 | Accuracy |")
    print("| --- | --- | --- | --- | --- |")
    for row in hybrid_rows:
        marker = " **best**" if row is best else ""
        print(
            f"| {row['threshold']:.3f} | {row['precision']:.3f} | {row['recall']:.3f} "
            f"| {row['f1']:.3f} | {row['accuracy']:.3f}{marker} |"
        )
    print(f"\nVector only:  F1={vector_best['f1']:.3f} at {vector_best['threshold']:.3f} "
          f"(precision {vector_best['precision']:.3f}, recall {vector_best['recall']:.3f})")
    print(f"With guard:   F1={best['f1']:.3f} at {best['threshold']:.3f} "
          f"(precision {best['precision']:.3f}, recall {best['recall']:.3f})")
    print(f"Wrote {output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
