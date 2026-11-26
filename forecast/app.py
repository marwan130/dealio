"""FastAPI wrapper around the 7-day price-drop model.

The API is the only caller. It posts the stored price history for one product
and gets a probability, a wait/buy hint, and the baseline for context. The
service is fail-open: missing history, a missing model file and malformed
input all return 200 with ``available: false`` (or a baseline-only answer),
never a 500 that would break a product page.
"""

from __future__ import annotations

import json
import logging
import math
import os
import time
from datetime import datetime
from pathlib import Path

from fastapi import FastAPI
from pydantic import BaseModel, Field, field_validator

from baseline import BASELINE_NAME, baseline_probability, baseline_score
from features import FEATURES, MIN_POINTS, build_features, expected_change_pct

HERE = Path(__file__).resolve().parent
MODEL_PATH = Path(os.environ.get("MODEL_PATH", HERE / "artifacts" / "model.joblib"))
META_PATH = MODEL_PATH.with_name("meta.json")

logging.basicConfig(level=logging.INFO, format="%(message)s")
logger = logging.getLogger("forecast")

app = FastAPI(title="Dealio price forecast", version="1.0.0")

_STATE: dict = {"bundle": None, "meta": None, "loaded": False}


class PricePoint(BaseModel):
    date: datetime | None = None
    price: float = Field(gt=0)

    @field_validator("price")
    @classmethod
    def _finite_price(cls, value: float) -> float:
        # JSON parsers accept NaN/Infinity; a price series must not.
        if not math.isfinite(value):
            raise ValueError("price must be finite")
        return value


class PredictRequest(BaseModel):
    productId: str | None = None
    currency: str | None = None
    history: list[PricePoint] = Field(min_length=1, max_length=2000)


class BaselineResponse(BaseModel):
    model: str
    probability: float
    threshold: float
    recommendation: str


class PredictResponse(BaseModel):
    available: bool
    reason: str | None = None
    horizonDays: int = 7
    points: int = 0
    dropProbability: float | None = None
    recommendation: str | None = None
    expectedChangePct: float | None = None
    model: str | None = None
    modelVersion: str | None = None
    trainedAt: str | None = None
    baseline: BaselineResponse | None = None


def load_artifacts() -> tuple[dict | None, dict | None]:
    if _STATE["loaded"]:
        return _STATE["bundle"], _STATE["meta"]
    _STATE["loaded"] = True
    try:
        import joblib

        if MODEL_PATH.exists():
            _STATE["bundle"] = joblib.load(MODEL_PATH)
            logger.info("forecast_model_loaded path=%s", MODEL_PATH)
        else:
            logger.warning("forecast_model_missing path=%s (baseline only)", MODEL_PATH)
        if META_PATH.exists():
            _STATE["meta"] = json.loads(META_PATH.read_text(encoding="utf-8"))
    except Exception as error:  # noqa: BLE001 - must not stop the service
        logger.warning("forecast_model_load_failed error=%s", error)
    return _STATE["bundle"], _STATE["meta"]


def score_prices(prices: list[float], bundle: dict | None, meta: dict | None) -> dict:
    if any(not math.isfinite(price) for price in prices):
        return {
            "available": False,
            "reason": "Price history contains a non-finite value",
            "points": len(prices),
        }

    features = build_features(prices)
    if features is None:
        return {
            "available": False,
            "reason": f"Not enough price history: {len(prices)} points, {MIN_POINTS} needed",
            "points": len(prices),
        }

    baseline_threshold = float(
        (bundle or {}).get("baseline_threshold")
        or (meta or {}).get("test", {}).get("baseline", {}).get("threshold")
        or 0.01
    )
    score = baseline_score(features)
    baseline = {
        "model": BASELINE_NAME,
        "probability": baseline_probability(score, baseline_threshold),
        "threshold": round(baseline_threshold, 4),
        "recommendation": "wait" if score >= baseline_threshold else "buy",
    }

    probability: float | None = None
    threshold = baseline_threshold
    model_name = BASELINE_NAME
    model_version = None
    trained_at = None

    # The feature list is frozen. A model trained against a different order
    # would silently score the wrong columns, so treat a mismatch as a missing
    # model and answer with the baseline instead. The bundle carries the list;
    # meta is a fallback for older artifacts.
    model_usable = bool(bundle and bundle.get("model") is not None)
    if model_usable:
        expected = bundle.get("features")
        if expected is None and meta is not None:
            expected = meta.get("features")
        if expected != FEATURES:
            logger.warning(
                "forecast_model_features_mismatch expected=%s actual=%s",
                expected,
                FEATURES,
            )
            model_usable = False

    if model_usable:
        try:
            probabilities = bundle["model"].predict_proba(
                [[features[name] for name in FEATURES]]
            )
            probability = round(min(max(float(probabilities[0][1]), 0.0), 1.0), 4)
            threshold = float(bundle.get("threshold", baseline_threshold))
            model_name = bundle.get("model_name", "hist-gradient-boosting-v1")
            model_version = bundle.get("model_version")
            trained_at = bundle.get("trained_at")
        except Exception as error:  # noqa: BLE001 - fall back to the baseline
            logger.warning("forecast_model_predict_failed error=%s", error)
            probability = None

    if probability is None:
        # Missing or unusable model: still answer with the transparent baseline.
        threshold = baseline_threshold
        probability = baseline["probability"]
        model_name = BASELINE_NAME
        model_version = None
        trained_at = None

    return {
        "available": True,
        "reason": None,
        "horizonDays": int((bundle or {}).get("horizon_days") or 7),
        "points": len(prices),
        "dropProbability": probability,
        "recommendation": "wait" if probability >= threshold else "buy",
        "expectedChangePct": expected_change_pct(features),
        "model": model_name,
        "modelVersion": model_version,
        "trainedAt": trained_at,
        "baseline": baseline,
    }


@app.get("/health")
def health() -> dict:
    bundle, meta = load_artifacts()
    return {
        "status": "ok",
        "modelLoaded": bool(bundle and bundle.get("model") is not None),
        "features": len(FEATURES),
        "horizonDays": (meta or {}).get("horizon_days", 7),
    }


@app.post("/predict", response_model=PredictResponse)
def predict(request: PredictRequest) -> PredictResponse:
    started = time.perf_counter()
    bundle, meta = load_artifacts()

    history = request.history
    if all(point.date is not None for point in history):
        history = sorted(history, key=lambda point: point.date)
    prices = [point.price for point in history][-180:]

    try:
        result = score_prices(prices, bundle, meta)
    except Exception as error:  # noqa: BLE001 - a product page must not 500
        logger.warning(
            "forecast_scoring_failed product=%s error=%s", request.productId or "-", error
        )
        result = {
            "available": False,
            "reason": "Forecast unavailable",
            "points": len(prices),
        }

    logger.info(
        "forecast product=%s points=%d available=%s probability=%s recommendation=%s latency_ms=%d",
        request.productId or "-",
        len(prices),
        result["available"],
        result.get("dropProbability"),
        result.get("recommendation"),
        (time.perf_counter() - started) * 1000,
    )
    return PredictResponse(**result)
