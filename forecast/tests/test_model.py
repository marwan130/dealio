import math

import pytest

from baseline import (
    baseline_probability,
    baseline_score,
    classification_metrics,
    roc_auc,
    tune_threshold,
)
from dataset import TRAIN_END, VALIDATION_END, generate_rows, split_rows, summarise
from features import FEATURES, MIN_POINTS, build_features, drops_within, expected_change_pct


def test_features_need_minimum_history():
    assert build_features([100.0] * (MIN_POINTS - 1)) is None
    assert build_features([100.0] * MIN_POINTS) is not None


def test_features_reject_non_positive_prices():
    prices = [100.0] * MIN_POINTS
    prices[-1] = 0
    assert build_features(prices) is None


def test_features_are_finite_and_in_frozen_order():
    prices = [100.0 + index * 0.5 for index in range(40)]
    features = build_features(prices)

    assert list(features) == FEATURES
    assert all(math.isfinite(value) for value in features.values())


def test_features_detect_an_uptrend():
    rising = [100.0 * (1.01 ** index) for index in range(30)]
    falling = [100.0 * (0.99 ** index) for index in range(30)]

    assert build_features(rising)["slope14_pct_day"] > 0
    assert build_features(falling)["slope14_pct_day"] < 0


def test_drop_label_respects_horizon_and_threshold():
    prices = [100.0, 100.0, 101.0, 97.0, 99.0, 99.0, 99.0, 99.0]

    assert drops_within(prices, 0) == 1  # 97 is 3% below 100 within 7 days
    assert drops_within(prices, 1) == 1
    assert drops_within(prices, 2) == 1
    assert drops_within(prices, 3) == 0  # only flat prices after that


def test_drop_label_ignores_small_moves():
    prices = [100.0] * 8
    prices[4] = 99.0  # 1% is below the 2% threshold
    assert drops_within(prices, 0) == 0


def test_expected_change_is_bounded_and_follows_trend():
    rising = build_features([100.0 * (1.01 ** index) for index in range(30)])
    falling = build_features([100.0 * (0.98 ** index) for index in range(30)])

    assert expected_change_pct(rising) > 0
    assert expected_change_pct(falling) < 0
    assert -25 <= expected_change_pct(falling) <= 25


def test_generator_is_deterministic():
    first = generate_rows(seed=11, series_count=8)
    second = generate_rows(seed=11, series_count=8)
    other = generate_rows(seed=12, series_count=8)

    assert [row.day for row in first] == [row.day for row in second]
    assert [row.label for row in first] == [row.label for row in second]
    assert [row.features for row in first] != [row.features for row in other]


def test_split_is_strictly_chronological():
    splits = split_rows(generate_rows(seed=3, series_count=40))

    assert splits["train"] and splits["validation"] and splits["test"]
    assert max(row.day for row in splits["train"]) < TRAIN_END.isoformat()
    assert min(row.day for row in splits["validation"]) >= TRAIN_END.isoformat()
    assert max(row.day for row in splits["validation"]) < VALIDATION_END.isoformat()
    assert min(row.day for row in splits["test"]) >= VALIDATION_END.isoformat()

    summary = summarise(splits)
    for split in ("train", "validation", "test"):
        assert 0.05 < summary[split]["drop_rate"] < 0.6


def test_baseline_score_follows_mean_reversion():
    features = {"ma7_vs_ma30": 0.03}
    assert baseline_score(features) == pytest.approx(0.03)
    assert baseline_probability(0.03, 0.02) > baseline_probability(0.0, 0.02)


def test_metrics_hand_checked_confusion_matrix():
    metrics = classification_metrics([1, 1, 0, 0], [1, 0, 1, 0])

    assert metrics["precision"] == 0.5
    assert metrics["recall"] == 0.5
    assert metrics["f1"] == 0.5
    assert metrics["accuracy"] == 0.5


def test_roc_auc_handles_perfect_and_inverted_scores():
    assert roc_auc([0, 0, 1, 1], [0.1, 0.2, 0.8, 0.9]) == 1.0
    assert roc_auc([0, 0, 1, 1], [0.9, 0.8, 0.2, 0.1]) == 0.0
    assert roc_auc([0, 1], [0.5, 0.5]) == 0.5


def test_threshold_tuning_finds_the_separating_value():
    threshold, metrics = tune_threshold([0.1, 0.2, 0.8, 0.9], [0, 0, 1, 1])

    assert 0.2 < threshold <= 0.8
    assert metrics["f1"] == 1.0
