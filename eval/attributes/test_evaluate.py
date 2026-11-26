import math

from eval.attributes.evaluate import evaluate, model_token_f1, normalise


def test_normalise_capacity_and_spelling():
    assert normalise("256 GB") == "256gb"
    assert normalise("Space Grey") == "space gray"
    assert normalise("  ") is None


def test_model_token_f1_partial_match():
    assert math.isclose(model_token_f1("iPhone 15 Pro Max", "iPhone 15 Pro"), 0.857142857, rel_tol=1e-5)
    assert model_token_f1(None, None) == 1.0
    assert model_token_f1("iPhone 15", "Galaxy S24") == 0.0


def test_evaluate_counts_categories_and_latency():
    records = [
        {"id": "1", "brand": "Apple", "model": "iPhone 15", "storage": "256GB", "color": "Black", "condition": "new"},
        {"id": "2", "brand": "Samsung", "model": "Galaxy S24", "storage": None, "color": None, "condition": "unknown"},
    ]
    predictions = {
        "1": {"brand": "Apple", "model": "iPhone 15", "storage": "256 GB", "color": "Black", "condition": "new", "latencyMs": 100, "promptTokens": 50, "completionTokens": 10},
        "2": {"brand": "Samsung", "model": "Galaxy S24 Ultra", "storage": None, "color": "Black", "condition": "unknown", "latencyMs": 200, "promptTokens": 50, "completionTokens": 10},
    }
    report = evaluate(records, predictions)
    assert report["field_accuracy"]["brand"] == 1.0
    assert report["field_accuracy"]["color"] == 0.5
    assert report["categorical_accuracy"] == 0.875
    assert report["latency_ms"]["p50"] == 150
    assert report["estimated_cost_usd_per_1000"] > 0
