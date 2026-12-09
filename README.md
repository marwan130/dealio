<h1 align="center">
  <img src="docs/media/dealio-logo.png" alt="Dealio" width="220" />
</h1>

Dealio is a product discovery and automatic price tracking application. The repository contains a rebuilt React frontend, layered ASP.NET Core API, PostgreSQL database, a RabbitMQ-backed targeted scrape workflow, and a Python Scrapling worker.

It also ships four measured AI features: semantic cross-store matching, LLM attribute extraction, natural-language catalog search, and a seven-day price-drop forecast. Each one has an offline evaluation set, unit tests, and recorded results in [`eval/`](eval/). The numbers in this README come from those result files, not from estimates.

## Demo

<p align="center">
  <a href="docs/media/pricetracker-demo.mp4">
    <img src="docs/media/pricetracker-poster.jpg" alt="Dealio demo: Discover page with search results and price-tracked products" width="760" />
  </a>
</p>

<p align="center">
  <a href="docs/media/pricetracker-demo.mp4"><strong>▶ Watch the 3-minute demo</strong></a>
  <br />
  <sub>Search, track a product, compare offers, and read price history.</sub>
</p>

## Project areas

- [Server and API](docs/SERVER.md)
- [Client](docs/CLIENT.md)
- [Scraping workflow and message contracts](docs/SCRAPER.md)
- [Local quality and security tools](docs/LOCAL-QUALITY-TOOLS.md)
- [Contribution guide](docs/CONTRIBUTING.md)

## AI features

| Feature                 | How it works                                                                                                                                                                                                                                                                                                  | Where it runs                                                                       |
| ----------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------- |
| Semantic matching       | Product title and spec text are embedded with Gemini (`gemini-embedding-001`, 768 dimensions), stored in the one-to-one `ProductEmbeddings` table with a pgvector HNSW index, and compared across stores. A deterministic spec guard (brand, storage, model tokens) rejects implausible pairs before they are merged. | `ProductMatchingService`, `GeminiEmbeddingService`, `ProductEnrichmentWorker` |
| Product specifications  | A signed-in user can request an LLM-researched sheet. Catalog sheets are cached in `ProductSpecs`; candidate detail pages can request a transient sheet by product name. The compare view aligns each sheet by its field labels. | `GeminiProductSpecService`, `ProductDetailsPage`, `ComparePage` |
| Attribute extraction    | The title is parsed into strict JSON (`brand`, `model`, `storage`, `color`, `condition`), validated, and cached in Redis by title hash. Provider failures fall back to a heuristic parser without breaking the request.                                                                             | `GeminiAttributeExtractor`, `ProductAttributeService`                           |
| Natural-language search | The query becomes structured filters plus a query embedding. Hard filters are applied in SQL and results are ranked by cosine similarity, with a similarity-only retry when soft filters are too narrow. Results are scoped to the selected market when one is set. Parsed queries and embeddings are cached. | `GeminiQueryParser`, `NaturalSearchService`                                     |
| Price forecast          | A Python service scores the stored observation series and returns `wait` / `buy`, a drop probability, and a moving-average baseline for context. A missing service or short history returns `available: false`, never an API error.                                                                     | `forecast/`, `PriceForecastService`                                             |

Embedding work is queued through the existing RabbitMQ outbox and retried by a self-healing sweep, so product writes stay fast and a failed embedding never blocks a scrape. Every provider call logs kind, latency, token usage where available, and outcome as `ai_call ...`; keys are read from environment variables only.

### AI endpoints

All routes are under the existing API prefix and use the shared `search` rate limit where they can reach a provider.

| Method | Route | Purpose |
| --- | --- | --- |
| `GET` | `/v1/products/natural-search?q=...` | Parsed-filter + vector search. Echoes the parsed filters and the `relaxed` flag. |
| `GET` | `/v1/products/{productId}/attributes` | Cached attributes for one product. |
| `POST` | `/v1/products/{productId}/attributes/extract` | Extract and persist attributes; an existing row is returned without a provider call. |
| `POST` | `/v1/products/attributes/parse` | Parse a title without writing a product; used by the evaluation suite. |
| `GET` | `/v1/products/{productId}/specs` | Cached LLM product specifications, when available. |
| `POST` | `/v1/products/{productId}/specs/generate` | Authenticated spec research, cached per catalog product. |
| `POST` | `/v1/products/specs/generate-by-name` | Authenticated transient research for a candidate not yet in the catalog. |
| `GET` | `/v1/products/{productId}/price-forecast` | Seven-day drop outlook. Always `200`; `available: false` when history is short or the service is down. |
| `POST` | `forecast:8000/predict` | Internal forecast-service route, private to the Compose network. |

The Discover search box calls natural search on the first page and falls back to the existing store discovery feed if the endpoint is empty or unavailable, so results keep the same layout either way. The product page shows the wait/buy hint only when a forecast is available.

### Configuration

Add these to `docker/.env` (see [`docker/.env.example`](docker/.env.example)):

| Variable                          | Default                   | Notes                                                                                  |
| --------------------------------- | ------------------------- | -------------------------------------------------------------------------------------- |
| `GEMINI_API_KEY`                | empty                     | Required for embeddings, query parsing, and attributes. Keep it out of source control. |
| `GEMINI_EMBEDDING_MODEL`        | `gemini-embedding-001`  | 768 dimensions.                                                                        |
| `EMBEDDING_MATCH_THRESHOLD`     | `0.79`                  | Tuned on the labelled matching pairs.                                                  |
| `GEMINI_ATTRIBUTE_MODEL`        | `gemini-3.5-flash-lite` | Attribute extraction model.                                                            |
| `GEMINI_QUERY_MODEL`            | `gemini-3.5-flash-lite` | Query parser model.                                                                    |
| `NATURAL_SEARCH_MIN_SIMILARITY` | `0.55`                  | Cosine cutoff for retrieval.                                                           |
| `FORECAST_TIMEOUT_MS`           | `2500`                  | API-side forecast timeout.                                                             |

The database image is `pgvector/pgvector:pg16`. The `AddProductEmbeddings` migration creates a one-to-one `ProductEmbeddings` table with the HNSW-indexed vector, and `AddProductAttributes` creates the attribute table. The API applies migrations on startup in development.

## Local setup

Copy `docker/.env.example` to `docker/.env`, replace every sample secret, then run:

```powershell
docker compose --env-file docker/.env -f docker/docker-compose.yml up --build
```

The frontend is served on port 3000 and the API on port 5001. PostgreSQL, Redis, RabbitMQ, and the forecast service are private to the Compose network.

For separate development processes:

```powershell
dotnet run --project server/Dealio.API
npm --prefix client run dev
```

The API applies additive EF migrations on startup. Production should use a reviewed migration procedure and a verified backup before schema changes.

`appsettings.Development.json` contains no credentials. Local runs read them from .NET user-secrets or environment variables:

```powershell
dotnet user-secrets set "ConnectionStrings:Default" "Host=localhost;Port=5432;Database=dealio_db;Username=postgres;Password=<local-password>" --project server/Dealio.API
dotnet user-secrets set "Jwt:Secret" "<local-signing-key>" --project server/Dealio.API
```

Older revisions embedded a development JWT signing key in tracked test fixtures. Rotate it before any deployment; removing it from the current tree does not erase it from git history.

## Evaluation

Each evaluation script writes a machine-readable result file next to its data. Run them against a local API with `GEMINI_API_KEY` set; the search evaluation also needs the seeded eval catalog.

```powershell
# 140 labelled same-product / different-product pairs
python eval/matching/evaluate.py --out eval/matching/results.json

# 60 labelled titles (needs the API)
python eval/attributes/evaluate.py --throttle 4

# 40 queries over 64 seeded products (needs the API)
python eval/search/seed_catalog.py --apply
python eval/search/evaluate.py --api http://127.0.0.1:5001
python eval/search/seed_catalog.py --clean

# deterministic training + chronological test report
python eval/forecast/evaluate.py
```

Unit tests for the evaluation logic and the forecast service run without network access:

```powershell
python -m pytest eval -q
python -m pytest forecast/tests -q
```

### 1. Semantic matching

140 pairs (70 positives, 70 negatives), threshold swept from 0.50 to 0.95.

| Method              | Threshold | Precision | Recall | F1     | Accuracy |
| ------------------- | --------- | --------- | ------ | ------ | -------- |
| Vector only         | 0.82      | 0.6226    | 0.9429 | 0.7500 | 0.6857   |
| Vector + spec guard | 0.79      | 0.9437    | 0.9571 | 0.9504 | 0.9500   |

The guard rejected 67 pairs at the chosen threshold: 64 true non-matches and 3 true matches. Positive pairs averaged 0.886 cosine similarity and negative pairs 0.829, which is why the useful threshold sits lower than the ranges usually quoted for OpenAI embeddings. Limits: 140 pairs is a small sample, and the guard is intentionally conservative about storage and model tokens.

### 2. Attribute extraction

60 titles, compared field by field.

| Field                       | Accuracy |
| --------------------------- | -------- |
| Brand                       | 1.0000   |
| Storage                     | 0.9833   |
| Color                       | 1.0000   |
| Condition                   | 1.0000   |
| Categorical fields combined | 0.9958   |

`model` is scored separately because it is free text: exact match 0.8167, token-level F1 0.9449. The single storage error is a `24000mAh` power-bank capacity read as storage; the schema has no capacity field, and the eval labels it as unknown.

| Measure                   | Result                   |
| ------------------------- | ------------------------ |
| Latency p50 / p95         | 1705 ms / 6999 ms        |
| Estimated cost            | $0.02786 per 1000 titles |
| Cache hit rate during run | 3.33%                    |

Cost uses measured prompt and completion tokens at published list prices. The p95 includes Gemini free-tier throttling and retries; warm cached responses are served from Redis without a provider call.

### 3. Natural-language search

40 queries over a 64-product seeded catalog. Retrieval is scored at 10 results, while the product-focused metrics use the first five.

| Metric                                                                 | Result                       |
| ---------------------------------------------------------------------- | ---------------------------- |
| Correct product at rank 1                                              | 0.9000                       |
| Hit@5                                                                  | 0.9750                       |
| Precision@5                                                            | 0.7000                       |
| Recall@5                                                               | 0.9325                       |
| MRR                                                                    | 0.9333                       |
| Filter field accuracy (brand, category, color, storage, min/max price) | 1.0000                       |
| Queries with every expected filter exact                               | 1.0000 (34 scorable queries) |

Parser mix was 25 Gemini and 15 heuristic fallbacks; every result came from vector retrieval, and one query needed the soft-filter relaxation. The heuristic path is part of the measured system because the Gemini free tier returns `429` under sustained load.

| Path                                                  | p50     | p95       |
| ----------------------------------------------------- | ------- | --------- |
| Cold request (parse + embed + retrieve)               | 1281 ms | 2756.8 ms |
| Retrieval only                                        | 4 ms    | 13 ms     |
| Warm request (Redis-cached parse and query embedding) | 11.6 ms | 21.1 ms   |

Caching makes repeat searches instant; provider calls take most of the cold-path time, not vector queries.

### 4. Seven-day price-drop forecast

The model predicts whether any price in the next seven days will be at least 2% below today's price. It uses 18 frozen features (moving averages, slopes, drawdown, volatility, change frequency) and a chronological split: 51,207 training rows before 2025-10-01, 10,459 validation rows through 2025-12-31, and 24,976 test rows from 2026-01-01. Thresholds were tuned on validation only; the test block was scored once. Training is deterministic (no random early-stopping holdout), so rerunning the script produces the same model.

| Model                       | Threshold | Accuracy | Precision | Recall | F1     | ROC-AUC |
| --------------------------- | --------- | -------- | --------- | ------ | ------ | ------- |
| Moving-average baseline     | 0.02      | 0.6844   | 0.1730    | 0.1434 | 0.1568 | 0.5426  |
| Histogram gradient boosting | 0.21      | 0.6979   | 0.3810    | 0.7614 | 0.5078 | 0.7945  |

On the simulated test split, the model finds about three quarters of drops, but precision is 0.38: of the days it flags, roughly 38% contain a drop. Read `wait` as "a drop is more likely than usual", not as a promise.

**The training data is simulated.** The live database currently has only a few dozen observations with at most five points per listing, which cannot support a time-based train/test split. `forecast/dataset.py` generates deterministic series from four documented behaviours (stable, promo, clearance, volatile) with a fixed seed, and the Docker build trains from that generator so the shipped model matches the code. The result table measures the synthetic distribution, not live-market accuracy. When real history reaches a usable volume, replace `load_rows` with a CSV/database source; the features, split, and evaluation stay unchanged.

The service is fail-open. A short series, a missing model artifact, or an unreachable service returns `available: false` or the baseline-only answer, and the product page omits the hint. Live verification on a 45-point seeded series returned the model answer in 6-8 ms warm server time; a 5-point series returned `available: false` with the point count.

### Known evaluation limits

- Gemini's free tier rate-limits sustained text requests, so the parser mix changes between runs and the attribute p95 includes throttling.
- Price filters compare raw amounts across currencies, so pre-existing non-EGP products can match an EGP query. This stems from existing catalog data rather than the search parser.
- Market scoping compares `Stores.Country` with the market's country name or two-letter code. A store row with some other spelling is not matched; the import path writes the country name, and the eval seed writes the code.
- The search catalog is a fixed 64-product eval fixture, and the forecast model is trained on simulated history. Both are documented above rather than presented as production accuracy.
- All evaluation numbers are single runs on the local Compose stack. They are reproducible with the commands above, but they are not confidence intervals.
- The anonymous attribute endpoints are rate-limited and title-cached. Two simultaneous first-time extracts of the same brand-new product can each call the provider; the stored row is identical either way.

## Checks

```powershell
dotnet build server/Dealio.slnx
dotnet test server/Dealio.Tests/Dealio.Tests.csproj
npm --prefix client run build
python -m pytest scraper/tests -q
python -m pytest eval -q
python -m pytest forecast/tests -q
docker compose --env-file docker/.env.example -f docker/docker-compose.yml config --quiet
```
