"""Feature extraction and label definition for the 7-day price-drop model.

One row is "what did the price series look like at the close of day t". Every
feature uses only observations at or before t, so the label (a drop within the
next seven days) is never visible to the model.

The feature names are frozen: the training script writes them into
artifacts/meta.json and the API refuses to score when the incoming order does
not match. That makes a stale model loud instead of silently wrong.
"""

from __future__ import annotations

import math
from statistics import pstdev

MIN_POINTS = 14
HORIZON_DAYS = 7
DROP_THRESHOLD = 0.02  # 2% or more counts as a real price drop

FEATURES = [
    "last_vs_ma7",
    "last_vs_ma14",
    "last_vs_ma30",
    "ma7_vs_ma30",
    "ma7_vs_ma14",
    "std7_pct",
    "std14_pct",
    "slope7_pct_day",
    "slope14_pct_day",
    "last_vs_min30",
    "last_vs_max30",
    "drawdown30",
    "change_days7",
    "change_days14",
    "days_since_change",
    "range30_pct",
    "last_change_pct",
    "volatility30",
]


def _mean(values: list[float]) -> float:
    return sum(values) / len(values)


def _ratio(numerator: float, denominator: float) -> float:
    return numerator / denominator - 1.0 if denominator else 0.0


def _slope_pct_day(values: list[float]) -> float:
    """Least-squares slope of log price per day, as a daily percentage."""
    n = len(values)
    if n < 2 or any(value <= 0 for value in values):
        return 0.0
    mean_x = (n - 1) / 2
    mean_y = _mean([math.log(value) for value in values])
    denominator = sum((index - mean_x) ** 2 for index in range(n))
    if denominator == 0:
        return 0.0
    slope = sum(
        (index - mean_x) * (math.log(value) - mean_y)
        for index, value in enumerate(values)
    ) / denominator
    return math.expm1(slope)


def build_features(prices: list[float]) -> dict[str, float] | None:
    """Return the feature row for the latest observation, or None.

    Fewer than MIN_POINTS observations is not a modelling problem, it is a
    missing-data problem: the API reports ``available: false`` instead of
    guessing from three scrapes.
    """
    if len(prices) < MIN_POINTS:
        return None
    if any(price is None or price <= 0 for price in prices):
        return None

    values = [float(price) for price in prices]
    last = values[-1]
    ma7 = _mean(values[-7:])
    ma14 = _mean(values[-14:])
    window30 = values[-30:]
    ma30 = _mean(window30)
    low30 = min(window30)
    high30 = max(window30)

    changes7 = sum(
        1 for previous, current in zip(values[-8:-1], values[-7:]) if current != previous
    )
    changes14 = sum(
        1 for previous, current in zip(values[-15:-1], values[-14:]) if current != previous
    )

    days_since_change = 0
    for index in range(len(values) - 1, 0, -1):
        if values[index] != values[index - 1]:
            break
        days_since_change += 1

    previous = values[-2]
    return {
        "last_vs_ma7": _ratio(last, ma7),
        "last_vs_ma14": _ratio(last, ma14),
        "last_vs_ma30": _ratio(last, ma30),
        "ma7_vs_ma30": _ratio(ma7, ma30),
        "ma7_vs_ma14": _ratio(ma7, ma14),
        "std7_pct": pstdev(values[-7:]) / last,
        "std14_pct": pstdev(values[-14:]) / last,
        "slope7_pct_day": _slope_pct_day(values[-7:]),
        "slope14_pct_day": _slope_pct_day(values[-14:]),
        "last_vs_min30": _ratio(last, low30),
        "last_vs_max30": _ratio(last, high30),
        "drawdown30": (high30 - last) / high30,
        "change_days7": changes7 / 7.0,
        "change_days14": changes14 / 14.0,
        "days_since_change": min(days_since_change, 30) / 30.0,
        "range30_pct": (high30 - low30) / ma30,
        "last_change_pct": _ratio(last, previous),
        "volatility30": pstdev(window30) / ma30,
    }


def drops_within(prices: list[float], index: int, horizon: int = HORIZON_DAYS,
                 threshold: float = DROP_THRESHOLD) -> int:
    """1 when any later price in the horizon is at least ``threshold`` lower."""
    current = prices[index]
    future = prices[index + 1:index + 1 + horizon]
    return int(any(price <= current * (1 - threshold) for price in future))


def expected_change_pct(features: dict[str, float], horizon: int = HORIZON_DAYS) -> float:
    """Simple, transparent effect size: the 14-day trend carried forward.

    This is deliberately not a model output. The drop probability answers
    "will it fall"; this answers "by how much", and a linear extrapolation is
    honest about how little it knows.
    """
    daily = features["slope14_pct_day"]
    return round(max(-0.25, min(0.25, daily * horizon)) * 100, 2)
