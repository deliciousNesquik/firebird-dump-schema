"""Makes tools/parity importable from the tests: pytest inserts only the test
directory into sys.path, while parity_check.py lives one level above."""

import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))
