#!/usr/bin/env python3
"""Train the forecast model on the fixed dataset and write eval results.

    python eval/forecast/evaluate.py

The split is chronological: train before 2025-10-01, validation
2025-10-01..2025-12-31 for threshold selection, test from 2026-01-01. The
script writes forecast/artifacts/model.joblib (used by the Docker image and
local API) and eval/forecast/results.json, which the README table quotes.
"""

from __future__ import annotations

import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent.parent
FORECAST_DIR = ROOT / "forecast"
if str(FORECAST_DIR) not in sys.path:
    sys.path.insert(0, str(FORECAST_DIR))

from train import main  # noqa: E402

if __name__ == "__main__":
    raise SystemExit(main([
        "--out", str(FORECAST_DIR / "artifacts"),
        "--json", str(HERE / "results.json"),
    ]))
