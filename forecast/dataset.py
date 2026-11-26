"""Deterministic price-history dataset for the drop model.

The live Dealio database currently holds a few dozen scrape points, which is
not enough to fit or validate a model honestly. This module therefore
generates labelled series with four documented behaviours (stable, promo
cycles, clearance, volatile) and a fixed seed, and the README says exactly
that. The split is by calendar date, never by random row, so the test set is
strictly in the future of the training set.

When real history reaches the same volume, point ``load_rows`` at a CSV dump
instead; the features and the split stay unchanged.
"""

from __future__ import annotations

import math
import random
from dataclasses import dataclass
from datetime import date, timedelta

from features import DROP_THRESHOLD, HORIZON_DAYS, MIN_POINTS, build_features, drops_within

DEFAULT_SEED = 7
DEFAULT_SERIES = 360

TRAIN_END = date(2025, 10, 1)
VALIDATION_END = date(2026, 1, 1)

REGIMES = ("stable", "promo", "clearance", "volatile")
REGIME_WEIGHTS = (0.28, 0.34, 0.22, 0.16)


@dataclass(frozen=True)
class Row:
    day: str
    features: dict[str, float]
    label: int


def _stable(rng: random.Random, length: int, start: float) -> list[float]:
    prices = [start]
    for _ in range(length - 1):
        step = 1 + rng.gauss(0, 0.0025)
        if rng.random() < 0.012:
            step *= 1 - rng.uniform(0.02, 0.06)
        prices.append(prices[-1] * step)
    return prices


def _promo(rng: random.Random, length: int, start: float) -> list[float]:
    prices: list[float] = []
    base = start
    factor = 1.0
    promo_left = 0
    next_promo = rng.randint(12, 40)
    for day in range(length):
        base *= 1 + rng.gauss(0.0001, 0.0008)
        if promo_left > 0:
            promo_left -= 1
            if promo_left == 0:
                factor = 1.0
                next_promo = day + rng.randint(20, 48)
        elif day >= next_promo:
            factor = 1 - rng.uniform(0.08, 0.25)
            promo_left = rng.randint(3, 9)
        prices.append(base * factor * (1 + rng.gauss(0, 0.003)))
    return prices


def _clearance(rng: random.Random, length: int, start: float) -> list[float]:
    prices = [start]
    days_to_cut = rng.randint(15, 35)
    for _ in range(length - 1):
        days_to_cut -= 1
        step = 1 + rng.gauss(-0.0004, 0.0015)
        if days_to_cut <= 0:
            step *= 1 - rng.uniform(0.04, 0.12)
            days_to_cut = rng.randint(15, 35)
        prices.append(max(1.0, prices[-1] * step))
    return prices


def _volatile(rng: random.Random, length: int, start: float) -> list[float]:
    prices = [start]
    anchor = start
    for _ in range(length - 1):
        reversion = (anchor - prices[-1]) / anchor * 0.02
        step = 1 + reversion + rng.gauss(0, 0.012)
        prices.append(max(1.0, prices[-1] * step))
    return prices


GENERATORS = {
    "stable": _stable,
    "promo": _promo,
    "clearance": _clearance,
    "volatile": _volatile,
}


def generate_rows(seed: int = DEFAULT_SEED, series_count: int = DEFAULT_SERIES) -> list[Row]:
    rng = random.Random(seed)
    rows: list[Row] = []
    for _ in range(series_count):
        regime = rng.choices(REGIMES, weights=REGIME_WEIGHTS, k=1)[0]
        length = rng.randint(90, 420)
        start_day = date(2024, 1, 1) + timedelta(days=rng.randint(0, 820))
        prices = GENERATORS[regime](rng, length, rng.uniform(300, 80_000))
        for index in range(MIN_POINTS - 1, len(prices) - HORIZON_DAYS):
            features = build_features(prices[: index + 1])
            if features is None:
                continue
            rows.append(
                Row(
                    day=(start_day + timedelta(days=index)).isoformat(),
                    features=features,
                    label=drops_within(prices, index),
                )
            )
    rows.sort(key=lambda row: row.day)
    return rows


def split_rows(rows: list[Row]) -> dict[str, list[Row]]:
    return {
        "train": [row for row in rows if row.day < TRAIN_END.isoformat()],
        "validation": [
            row for row in rows
            if TRAIN_END.isoformat() <= row.day < VALIDATION_END.isoformat()
        ],
        "test": [row for row in rows if row.day >= VALIDATION_END.isoformat()],
    }


def to_matrix(rows: list[Row], features: list[str]) -> tuple[list[list[float]], list[int]]:
    return (
        [[row.features[name] for name in features] for row in rows],
        [row.label for row in rows],
    )


def label_rate(rows: list[Row]) -> float:
    return sum(row.label for row in rows) / len(rows) if rows else 0.0


def summarise(splits: dict[str, list[Row]]) -> dict[str, dict[str, float | int | str]]:
    summary: dict[str, dict[str, float | int | str]] = {}
    for name, rows in splits.items():
        summary[name] = {
            "rows": len(rows),
            "first_day": rows[0].day if rows else "",
            "last_day": rows[-1].day if rows else "",
            "drop_rate": round(label_rate(rows), 4),
        }
    return summary


def horizon_information() -> dict[str, float | int]:
    return {"horizon_days": HORIZON_DAYS, "drop_threshold": DROP_THRESHOLD}


if __name__ == "__main__":  # pragma: no cover - manual inspection helper
    rows = generate_rows()
    splits = split_rows(rows)
    for name, part in splits.items():
        print(name, len(part), round(label_rate(part), 3), part[0].day, part[-1].day)
    print("mean |slope|", round(sum(abs(row.features["slope14_pct_day"]) for row in rows) / len(rows), 5))
    print("finite", all(math.isfinite(value) for row in rows for value in row.features.values()))
