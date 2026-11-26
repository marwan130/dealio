from datetime import date, timedelta

from fastapi.testclient import TestClient

from app import app, score_prices
from features import FEATURES

client = TestClient(app)


def series(days: int, step: float = 0.0, start: float = 1000.0) -> list[float]:
    return [start * (1 + step) ** index for index in range(days)]


class AlwaysDrops:
    def predict_proba(self, rows):
        return [[0.1, 0.9] for _ in rows]


def test_health_reports_model_state():
    response = client.get("/health")

    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "ok"
    assert body["features"] == len(FEATURES)


def test_short_history_is_unavailable_not_an_error():
    payload = {
        "productId": "p1",
        "history": [
            {"date": (date(2026, 1, 1) + timedelta(days=index)).isoformat(), "price": 100 + index}
            for index in range(5)
        ],
    }

    response = client.post("/predict", json=payload)

    assert response.status_code == 200
    assert response.json()["available"] is False
    assert "Not enough price history" in response.json()["reason"]


def test_full_history_returns_a_hint():
    payload = {
        "productId": "p1",
        "history": [
            {"date": (date(2026, 1, 1) + timedelta(days=index)).isoformat(), "price": 1000 - index * 2}
            for index in range(30)
        ],
    }

    response = client.post("/predict", json=payload)

    body = response.json()
    assert response.status_code == 200
    assert body["available"] is True
    assert body["recommendation"] in {"wait", "buy"}
    assert 0 <= body["dropProbability"] <= 1
    assert body["baseline"]["model"] == "moving-average-crossover"


def test_invalid_price_is_rejected():
    response = client.post("/predict", json={"history": [{"price": 0}]})
    assert response.status_code == 422


def test_model_probability_drives_the_recommendation():
    prices = series(30, step=-0.002)
    bundle = {
        "model": AlwaysDrops(),
        "features": FEATURES,
        "threshold": 0.5,
        "baseline_threshold": 0.01,
        "model_name": "test-model",
        "model_version": "test",
        "horizon_days": 7,
    }

    result = score_prices(prices, bundle, None)

    assert result["available"] is True
    assert result["dropProbability"] == 0.9
    assert result["recommendation"] == "wait"
    assert result["model"] == "test-model"


def test_missing_model_falls_back_to_the_baseline():
    prices = series(30, step=0.004)

    result = score_prices(prices, None, None)

    assert result["available"] is True
    assert result["model"] == "moving-average-crossover"
    assert result["recommendation"] in {"wait", "buy"}


def test_feature_order_mismatch_falls_back_to_the_baseline():
    prices = series(30, step=-0.002)
    bundle = {
        "model": AlwaysDrops(),
        "features": list(reversed(FEATURES)),
        "threshold": 0.5,
        "baseline_threshold": 0.01,
        "model_name": "test-model",
    }
    meta = {"features": list(reversed(FEATURES))}

    result = score_prices(prices, bundle, meta)

    # A model trained on a different column order must not be scored.
    assert result["model"] == "moving-average-crossover"
    assert result["dropProbability"] != 0.9


def test_model_without_a_feature_list_is_not_scored():
    prices = series(30, step=-0.002)
    bundle = {
        "model": AlwaysDrops(),
        "threshold": 0.5,
        "baseline_threshold": 0.01,
    }

    result = score_prices(prices, bundle, None)

    # Without a feature list the column order cannot be verified.
    assert result["model"] == "moving-average-crossover"
    assert result["dropProbability"] != 0.9
