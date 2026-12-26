"""Build the Controlled distribution. Reject a plugin of any other mode."""
from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bundle_runtime import build

if __name__ == "__main__":
    build(controlled=True)
