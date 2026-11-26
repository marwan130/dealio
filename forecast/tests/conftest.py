import sys
from pathlib import Path

FORECAST_DIR = Path(__file__).resolve().parent.parent
if str(FORECAST_DIR) not in sys.path:
    sys.path.insert(0, str(FORECAST_DIR))
