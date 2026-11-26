import math

from eval.matching.evaluate import best_row, cosine, embed_local, metrics, sweep


def test_cosine_identity_and_orthogonal():
    assert math.isclose(cosine([1.0, 0.0], [1.0, 0.0]), 1.0)
    assert math.isclose(cosine([1.0, 0.0], [0.0, 1.0]), 0.0, abs_tol=1e-9)


def test_metrics_confusion_counts():
    row = metrics(labels=[1, 1, 0, 0], scores=[0.9, 0.4, 0.8, 0.1], threshold=0.5)
    assert (row["tp"], row["fp"], row["tn"], row["fn"]) == (1, 1, 1, 1)
    assert row["precision"] == 0.5
    assert row["recall"] == 0.5
    assert row["f1"] == 0.5


def test_sweep_returns_expected_range():
    rows = sweep([1, 0], [0.9, 0.1], 0.5, 0.6, 0.05)
    assert len(rows) == 3
    assert rows[0]["threshold"] == 0.5
    assert rows[-1]["threshold"] == 0.6


def test_best_row_prefers_precision_on_tie():
    rows = [
        {"threshold": 0.7, "f1": 0.9, "precision": 0.8},
        {"threshold": 0.8, "f1": 0.9, "precision": 0.9},
    ]
    assert best_row(rows)["threshold"] == 0.8


def test_local_embedding_is_deterministic_and_discriminative():
    a, b, c = embed_local(
        [
            "Sony WH-1000XM5 Wireless Headphones Black",
            "Sony WH1000XM5 Bluetooth Headphones Black",
            "Samsung Galaxy S24 Ultra 512GB",
        ],
        256,
    )
    assert a == embed_local(["Sony WH-1000XM5 Wireless Headphones Black"], 256)[0]
    assert cosine(a, b) > cosine(a, c)
