#!/usr/bin/env python3
"""Seed (or remove) the eval catalog used by eval/search.

The catalog is 64 realistic marketplace titles stored in catalog.jsonl. This
script embeds each title with the same provider and the same text builder the
API uses, then writes products, attributes, embeddings, one store, one listing
and one price observation per product straight into the running database.

    python eval/search/seed_catalog.py            # print SQL size, do nothing
    python eval/search/seed_catalog.py --apply    # seed
    python eval/search/seed_catalog.py --clean    # remove every seeded row

Every row is namespaced by a fixed store id and deterministic product UUIDs,
so --clean removes exactly the seed and nothing else. Embeddings are cached in
eval/search/.cache/embeddings.json, so re-seeding costs no provider calls.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
CATALOG = HERE / "catalog.jsonl"
CACHE = HERE / ".cache" / "embeddings.json"

NAMESPACE = uuid.NAMESPACE_URL
STORE_ID = str(uuid.uuid5(NAMESPACE, "dealio-eval-store"))
DEFAULT_MODEL = "gemini-embedding-001"
DIMENSIONS = 768


def product_uuid(catalog_id: str) -> str:
    return str(uuid.uuid5(NAMESPACE, f"dealio-eval-product:{catalog_id}"))


def listing_uuid(catalog_id: str) -> str:
    return str(uuid.uuid5(NAMESPACE, f"dealio-eval-listing:{catalog_id}"))


def normalize(value: str) -> str:
    cleaned = "".join(c if c.isalnum() else " " for c in value.lower())
    seen: set[str] = set()
    tokens = [token for token in cleaned.split() if not (token in seen or seen.add(token))]
    return " ".join(tokens)


def embedding_text(product: dict) -> str:
    lines = [f"title: {normalize(product['name'])}"]
    if product.get("brand"):
        lines.append(f"brand: {normalize(product['brand'])}")
    if product.get("category"):
        lines.append(f"category: {normalize(product['category'])}")
    return "\n".join(lines) + "\n"


def read_env_key() -> str:
    key = os.environ.get("GEMINI_API_KEY", "").strip()
    if key:
        return key
    env_file = ROOT / "docker" / ".env"
    if env_file.exists():
        for line in env_file.read_text(encoding="utf-8").splitlines():
            if line.startswith("GEMINI_API_KEY="):
                return line.split("=", 1)[1].strip()
    return ""


def load_cache() -> dict[str, list[float]]:
    if not CACHE.exists():
        return {}
    return json.loads(CACHE.read_text(encoding="utf-8"))


def save_cache(cache: dict[str, list[float]]) -> None:
    CACHE.parent.mkdir(parents=True, exist_ok=True)
    CACHE.write_text(json.dumps(cache), encoding="utf-8")


def embed_batch(texts: list[str], key: str, model: str) -> list[list[float]]:
    body = json.dumps(
        {
            "requests": [
                {
                    "model": f"models/{model}",
                    "content": {"parts": [{"text": text}]},
                    "outputDimensionality": DIMENSIONS,
                }
                for text in texts
            ]
        }
    ).encode("utf-8")
    url = (
        "https://generativelanguage.googleapis.com/v1beta/models/"
        f"{model}:batchEmbedContents?key={urllib.parse.quote(key)}"
    )

    for attempt in range(6):
        request = urllib.request.Request(
            url, data=body, headers={"Content-Type": "application/json"}, method="POST"
        )
        try:
            with urllib.request.urlopen(request, timeout=120) as response:
                payload = json.loads(response.read().decode("utf-8"))
            vectors = [item["values"] for item in payload["embeddings"]]
            if len(vectors) != len(texts):
                raise RuntimeError("embedding count mismatch")
            return vectors
        except urllib.error.HTTPError as error:
            if error.code not in (429, 500, 502, 503, 504) or attempt == 5:
                message = error.read().decode("utf-8", errors="replace")[:400]
                raise RuntimeError(f"embedding failed: HTTP {error.code} {message}") from error
            time.sleep(min(60, 5 * (attempt + 1)))
    raise RuntimeError("embedding failed")


def embeddings_for(products: list[dict], model: str) -> dict[str, list[float]]:
    cache = load_cache()
    texts = {product["id"]: embedding_text(product) for product in products}
    missing = [pid for pid, text in texts.items()
               if hashlib.sha256(text.encode("utf-8")).hexdigest() not in cache]
    if not missing:
        print(f"embeddings: {len(texts)} cached")
        return {pid: cache[hashlib.sha256(texts[pid].encode('utf-8')).hexdigest()] for pid in texts}

    key = read_env_key()
    if not key:
        raise SystemExit("GEMINI_API_KEY is not set and docker/.env has no value")

    batch = 20
    for offset in range(0, len(missing), batch):
        slice_ids = missing[offset:offset + batch]
        vectors = embed_batch([texts[pid] for pid in slice_ids], key, model)
        for pid, vector in zip(slice_ids, vectors):
            cache[hashlib.sha256(texts[pid].encode("utf-8")).hexdigest()] = vector
        save_cache(cache)
        print(f"embeddings: {min(offset + batch, len(missing))}/{len(missing)} new")
        if offset + batch < len(missing):
            time.sleep(3)

    return {pid: cache[hashlib.sha256(texts[pid].encode("utf-8")).hexdigest()] for pid in texts}


def quote(value: str | None) -> str:
    if value is None:
        return "null"
    return "'" + value.replace("'", "''") + "'"


def vector_literal(values: list[float]) -> str:
    return "'[" + ",".join(f"{value:.6f}" for value in values) + "]'::vector"


def psql(sql: str) -> str:
    result = subprocess.run(
        ["docker", "exec", "-i", "dealio_db", "psql", "-U", "postgres",
         "-d", "price_tracker_db", "-v", "ON_ERROR_STOP=1", "-q"],
        input=sql,
        text=True,
        encoding="utf-8",
        capture_output=True,
    )
    if result.returncode != 0:
        raise SystemExit(f"psql failed:\n{result.stdout}\n{result.stderr}")
    return result.stdout


def category_ids() -> dict[str, int]:
    output = psql('select "CategoryId" || \'|\' || "Name" from "Categories";')
    mapping = {}
    for line in output.splitlines():
        line = line.strip()
        if "|" in line:
            raw_id, name = line.split("|", 1)
            mapping[name] = int(raw_id)
    return mapping


def build_seed_sql(products: list[dict], vectors: dict[str, list[float]], model: str) -> str:
    categories = category_ids()
    now = "now() at time zone 'utc'"
    statements = ["begin;"]

    product_ids = ", ".join(quote(product_uuid(product["id"])) for product in products)
    statements.append(f'delete from "Products" where "ProductId" in ({product_ids});')
    statements.append(f'delete from "Stores" where "StoreId" = {quote(STORE_ID)};')

    statements.append(
        'insert into "Stores" ("StoreId","Name","BaseUrl","Country","CurrencyCode","IsActive",'
        '"CreatedAt","ScraperType","ConsecutiveScrapeFailures") values ('
        f'{quote(STORE_ID)}, \'Dealio Eval Catalog\', \'https://eval.dealio.local\', \'EG\', '
        f'\'EGP\', true, {now}, 0, 0);'
    )

    for product in products:
        pid = product_uuid(product["id"])
        category_id = categories.get(product["category"])
        statements.append(
            'insert into "Products" ("ProductId","Name","Brand","CategoryId","Description","CreatedAt") values ('
            f'{quote(pid)}, {quote(product["name"])}, {quote(product.get("brand"))}, '
            f'{category_id if category_id is not None else "null"}, null, {now});'
        )
        statements.append(
            'insert into "ProductAttributes" ("ProductId","Brand","Model","Storage","Color","Condition",'
            '"Source","ModelName","PromptTokens","CompletionTokens","LatencyMs","CreatedAt","UpdatedAt") values ('
            f'{quote(pid)}, {quote(product.get("brand"))}, null, {quote(product.get("storage"))}, '
            f'{quote(product.get("color"))}, \'unknown\', \'seed\', \'seed\', 0, 0, 0, {now}, {now});'
        )

        text = embedding_text(product)
        source_hash = hashlib.sha256(text.encode("utf-8")).hexdigest()
        statements.append(
            'insert into "ProductEmbeddings" ("ProductId","Embedding","Model","SourceHash","UpdatedAtUtc") values ('
            f'{quote(pid)}, {vector_literal(vectors[product["id"]])}, {quote(model)}, '
            f'{quote(source_hash)}, {now});'
        )

        listing_id = listing_uuid(product["id"])
        product_url = f"https://eval.dealio.local/p/{product['id']}"
        statements.append(
            'insert into "StoreProductListings" ("ListingId","ProductId","StoreId","ProductUrl",'
            '"IsActive","LastScrapedAt","IsExcluded","HasVerifiedPrice") values ('
            f'{quote(listing_id)}, {quote(pid)}, {quote(STORE_ID)}, '
            f'{quote(product_url)}, true, {now}, false, true);'
        )
        statements.append(
            'insert into "PriceHistories" ("ListingId","Price","CurrencyCode","PriceInUsd","RecordedAt","ScrapedAt") values ('
            f'{quote(listing_id)}, {product["price"]}, {quote(product["currency"])}, null, '
            f'{now} - interval \'2 days\', {now});'
        )

    statements.append("commit;")
    return "\n".join(statements) + "\n"


def build_clean_sql() -> str:
    product_ids = ", ".join(
        quote(product_uuid(json.loads(line)["id"]))
        for line in CATALOG.read_text(encoding="utf-8").splitlines() if line.strip()
    )
    return (
        "begin;\n"
        f'delete from "Products" where "ProductId" in ({product_ids});\n'
        f'delete from "Stores" where "StoreId" = {quote(STORE_ID)};\n'
        "commit;\n"
    )


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--apply", action="store_true", help="execute the seed SQL")
    parser.add_argument("--clean", action="store_true", help="remove every seeded row")
    parser.add_argument("--model", default=os.environ.get("GEMINI_EMBEDDING_MODEL", DEFAULT_MODEL))
    args = parser.parse_args(argv)

    if args.clean:
        psql(build_clean_sql())
        print("Removed the eval catalog.")
        return 0

    products = [json.loads(line) for line in CATALOG.read_text(encoding="utf-8").splitlines() if line.strip()]
    if len(products) < 30:
        raise SystemExit(f"catalog too small: {len(products)}")

    vectors = embeddings_for(products, args.model)
    sql = build_seed_sql(products, vectors, args.model)
    print(f"SQL: {len(sql)} bytes, {len(products)} products")

    if args.apply:
        psql(sql)
        print(f"Seeded {len(products)} products into store {STORE_ID}.")
    else:
        print("Dry run. Pass --apply to write to the database.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
