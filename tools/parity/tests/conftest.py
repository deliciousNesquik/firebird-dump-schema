"""Makes tools/parity importable from the tests: pytest inserts only the test
directory into sys.path, while parity_check.py lives one level above."""

import os
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent.parent))


@pytest.fixture(autouse=True)
def _repo_root_env_isolated():
    """Deltas-citation resolution reads PARITY_REPO_ROOT (the tests' fake roots):
    a test that pins it must not leak the pin into the next test — a stale tmp
    root would fail every later load loudly, which is safe but confusing."""
    yield
    os.environ.pop("PARITY_REPO_ROOT", None)
