import math

from eval.search.evaluate import grade, parse_accuracy, percentile, product_uuid


def test_product_uuid_is_stable_and_namespaced():
    assert product_uuid("m01") == product_uuid("m01")
    assert product_uuid("m01") != product_uuid("m02")


def test_grade_rewards_correct_products():
    query = {"id": "q1", "query": "phones", "expect": ["m01", "m02"]}
    uuid_to_id = {product_uuid("m01"): "m01", product_uuid("m02"): "m02"}
    content = [
        {"productId": product_uuid("m01")},
        {"productId": product_uuid("m02")},
    ]

    row = grade(query, content, uuid_to_id)

    assert row["top1"] is True
    assert row["hit5"] is True
    assert row["precision5"] == 1.0
    assert row["recall5"] == 1.0
    assert row["mrr"] == 1.0


def test_grade_handles_misses_and_unknown_products():
    query = {"id": "q2", "query": "phones", "expect": ["m01"]}
    uuid_to_id = {product_uuid("m01"): "m01"}
    content = [
        {"productId": "not-in-catalog"},
        {"productId": product_uuid("m01")},
    ]

    row = grade(query, content, uuid_to_id)

    assert row["top1"] is False
    assert row["hit5"] is True
    assert row["precision5"] == 0.5
    assert row["mrr"] == 0.5


def test_grade_scores_empty_response_as_zero():
    row = grade({"id": "q3", "query": "phones", "expect": ["m01"]}, [], {})

    assert row["top1"] is False
    assert row["hit5"] is False
    assert row["precision5"] == 0.0
    assert row["mrr"] == 0.0


def test_parse_accuracy_compares_text_case_insensitively_and_prices_numerically():
    query = {
        "expectFilters": {
            "brand": "Apple",
            "category": "Mobile Phones",
            "maxPrice": 5000,
        }
    }
    filters = {"brand": "apple", "category": "mobile phones", "maxPrice": "5000.0"}

    assert parse_accuracy(query, filters) == {
        "brand": True,
        "category": True,
        "maxPrice": True,
    }


def test_parse_accuracy_flags_missing_and_wrong_fields():
    checks = parse_accuracy(
        {"expectFilters": {"brand": "Apple", "storage": "256GB"}},
        {"brand": None, "storage": "128GB"},
    )

    assert checks == {"brand": False, "storage": False}


def test_percentile_matches_nearest_rank():
    values = [10.0, 20.0, 30.0, 40.0, 50.0]

    assert percentile(values, 50) == 30.0
    assert percentile(values, 95) == 50.0
    assert math.isclose(percentile([], 95), 0.0)
