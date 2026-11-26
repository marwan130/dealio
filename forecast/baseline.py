"""Moving-average baseline and shared classification metrics.

The baseline is deliberately simple and explainable: a short moving average
below a long moving average means the price is in a downtrend, so it predicts
a further drop within the horizon. It gets its threshold tuned on the same
validation block as the model, so the comparison is apples to apples.
"""

from __future__ import annotations

import math

from features import HORIZON_DAYS

BASELINE_NAME = "moving-average-crossover"


def baseline_score(features: dict[str, float]) -> float:
    """Positive when the 7-day average sits above the 30-day average.

    Prices above their own recent trend are where promo cycles start, so this
    mean-reversion rule is the cheapest credible baseline. It still only uses
    averages, no learned weights.
    """
    return features["ma7_vs_ma30"]


def baseline_probability(score: float, threshold: float) -> float:
    """Map the score around the tuned threshold to a display probability.

    The baseline has no calibration of its own; this only turns a distance
    from the threshold into a 0..1 value so the API shape matches the model.
    """
    width = 0.02
    return round(1 / (1 + math.exp(-(score - threshold) / width)), 4)


def classification_metrics(labels: list[int], predictions: list[int]) -> dict[str, float | int]:
    true_positive = sum(1 for label, prediction in zip(labels, predictions) if label == 1 and prediction == 1)
    false_positive = sum(1 for label, prediction in zip(labels, predictions) if label == 0 and prediction == 1)
    true_negative = sum(1 for label, prediction in zip(labels, predictions) if label == 0 and prediction == 0)
    false_negative = sum(1 for label, prediction in zip(labels, predictions) if label == 1 and prediction == 0)

    total = len(labels)
    precision = true_positive / (true_positive + false_positive) if true_positive + false_positive else 0.0
    recall = true_positive / (true_positive + false_negative) if true_positive + false_negative else 0.0
    return {
        "rows": total,
        "accuracy": round((true_positive + true_negative) / total, 4) if total else 0.0,
        "precision": round(precision, 4),
        "recall": round(recall, 4),
        "f1": round(2 * precision * recall / (precision + recall), 4) if precision + recall else 0.0,
        "predicted_positive_rate": round((true_positive + false_positive) / total, 4) if total else 0.0,
        "true_positives": true_positive,
        "false_positives": false_positive,
        "true_negatives": true_negative,
        "false_negatives": false_negative,
    }


def tune_threshold(scores: list[float], labels: list[int]) -> tuple[float, dict[str, float | int]]:
    """Pick the threshold with the best validation F1, then the best recall."""
    best_threshold = 0.5
    best_metrics = classification_metrics(labels, [0] * len(labels))
    best_key = (-1.0, -1.0)
    for step in range(2, 96):
        threshold = step / 100
        predictions = [int(score >= threshold) for score in scores]
        metrics = classification_metrics(labels, predictions)
        key = (float(metrics["f1"]), float(metrics["recall"]))
        if key > best_key:
            best_key = key
            best_threshold = threshold
            best_metrics = metrics
    return best_threshold, best_metrics


def roc_auc(labels: list[int], scores: list[float]) -> float:
    """Rank-based AUC; handles ties with average ranks."""
    positives = sum(labels)
    negatives = len(labels) - positives
    if positives == 0 or negatives == 0:
        return 0.5
    order = sorted(range(len(scores)), key=lambda index: scores[index])
    ranks = [0.0] * len(scores)
    position = 0
    while position < len(order):
        end = position
        while end + 1 < len(order) and scores[order[end + 1]] == scores[order[position]]:
            end += 1
        average_rank = (position + end) / 2 + 1
        for index in range(position, end + 1):
            ranks[order[index]] = average_rank
        position = end + 1
    rank_sum = sum(rank for rank, label in zip(ranks, labels) if label == 1)
    return (rank_sum - positives * (positives + 1) / 2) / (positives * negatives)


def evaluate_predictions(labels: list[int], probabilities: list[float],
                         threshold: float) -> dict[str, float | int]:
    predictions = [int(probability >= threshold) for probability in probabilities]
    metrics = classification_metrics(labels, predictions)
    metrics["roc_auc"] = round(roc_auc(labels, probabilities), 4)
    metrics["threshold"] = threshold
    metrics["horizon_days"] = HORIZON_DAYS
    return metrics
