#!/usr/bin/env python3
"""Train and evaluate the 7-day price-drop model.

    python forecast/train.py --out forecast/artifacts --json eval/forecast/results.json

Three chronological blocks: train (before 2025-10-01), validation
(2025-10-01..2025-12-31, used only to pick thresholds), test (2026-01-01
onward, touched once). The moving-average baseline is scored on exactly the
same rows and its threshold is tuned on the same validation block, so the
comparison in the README is like for like.
"""

from __future__ import annotations

import argparse
import json
import sys
from datetime import datetime, timezone
from pathlib import Path

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

from baseline import (  # noqa: E402
    BASELINE_NAME,
    baseline_score,
    evaluate_predictions,
    tune_threshold,
)
from dataset import (  # noqa: E402
    generate_rows,
    horizon_information,
    split_rows,
    summarise,
    to_matrix,
)
from features import FEATURES  # noqa: E402

MODEL_NAME = "hist-gradient-boosting-v1"
MODEL_VERSION = "2026.11-drop-v1"


def build_model():
    from sklearn.ensemble import HistGradientBoostingClassifier

    # No random early-stopping holdout: the validation block is reserved for
    # threshold tuning and the test block is touched once. 300 boosted rounds
    # with l2 regularisation and 40-sample leaves are stable on this dataset.
    return HistGradientBoostingClassifier(
        max_iter=300,
        learning_rate=0.07,
        max_depth=6,
        min_samples_leaf=40,
        l2_regularization=1.0,
        random_state=7,
        early_stopping=False,
    )


def train(seed: int = 7, series_count: int = 360) -> tuple[dict, dict, dict]:
    from sklearn.metrics import log_loss

    splits = split_rows(generate_rows(seed=seed, series_count=series_count))
    x_train, y_train = to_matrix(splits["train"], FEATURES)
    x_validation, y_validation = to_matrix(splits["validation"], FEATURES)
    x_test, y_test = to_matrix(splits["test"], FEATURES)

    model = build_model()
    model.fit(x_train, y_train)

    validation_scores = list(model.predict_proba(x_validation)[:, 1])
    threshold, _ = tune_threshold(validation_scores, y_validation)
    validation_metrics = evaluate_predictions(y_validation, validation_scores, threshold)

    test_scores = list(model.predict_proba(x_test)[:, 1])
    model_metrics = evaluate_predictions(y_test, test_scores, threshold)

    baseline_scores = [baseline_score(row.features) for row in splits["validation"]]
    baseline_threshold, _ = tune_threshold(baseline_scores, y_validation)
    baseline_validation_metrics = evaluate_predictions(
        y_validation, baseline_scores, baseline_threshold
    )
    baseline_test_scores = [baseline_score(row.features) for row in splits["test"]]
    baseline_metrics = evaluate_predictions(
        y_test, baseline_test_scores, baseline_threshold
    )

    bundle = {
        "model": model,
        "features": FEATURES,
        "threshold": threshold,
        "baseline_threshold": baseline_threshold,
        "model_name": MODEL_NAME,
        "model_version": MODEL_VERSION,
        "trained_at": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        "horizon_days": horizon_information()["horizon_days"],
        "drop_threshold": horizon_information()["drop_threshold"],
        "seed": seed,
    }

    report = {
        "generated_at_utc": bundle["trained_at"],
        "model": MODEL_NAME,
        "model_version": MODEL_VERSION,
        "baseline": BASELINE_NAME,
        "horizon_days": horizon_information()["horizon_days"],
        "drop_threshold": horizon_information()["drop_threshold"],
        "dataset": {
            "source": "simulated",
            "reason": "live database has too few price observations to train on",
            "seed": seed,
            "series": series_count,
            "splits": summarise(splits),
        },
        "validation": {
            "model": {
                **validation_metrics,
                "log_loss": round(float(log_loss(y_validation, validation_scores)), 4),
            },
            "baseline": baseline_validation_metrics,
        },
        "test": {
            "model": model_metrics,
            "baseline": baseline_metrics,
            "lift": {
                "f1": round(float(model_metrics["f1"]) - float(baseline_metrics["f1"]), 4),
                "precision": round(float(model_metrics["precision"]) - float(baseline_metrics["precision"]), 4),
                "recall": round(float(model_metrics["recall"]) - float(baseline_metrics["recall"]), 4),
            },
        },
        "features": FEATURES,
    }
    return bundle, report, splits


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--out", type=Path, default=HERE / "artifacts")
    parser.add_argument("--json", type=Path, default=None,
                        help="write the full report here (eval/forecast/results.json)")
    parser.add_argument("--seed", type=int, default=7)
    parser.add_argument("--series", type=int, default=360)
    args = parser.parse_args(argv)

    import joblib

    bundle, report, _ = train(seed=args.seed, series_count=args.series)
    args.out.mkdir(parents=True, exist_ok=True)
    joblib.dump(bundle, args.out / "model.joblib")
    (args.out / "meta.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    for split in ("validation", "test"):
        print(f"\n{split}")
        print("| Model | Threshold | Accuracy | Precision | Recall | F1 | ROC-AUC |")
        print("| --- | --- | --- | --- | --- | --- | --- |")
        for name in ("baseline", "model"):
            row = report[split][name]
            print(
                f"| {name} | {row['threshold']:.2f} | {row['accuracy']:.3f} "
                f"| {row['precision']:.3f} | {row['recall']:.3f} "
                f"| {row['f1']:.3f} | {row['roc_auc']:.3f} |"
            )
    print(f"\nSaved model to {args.out / 'model.joblib'}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
