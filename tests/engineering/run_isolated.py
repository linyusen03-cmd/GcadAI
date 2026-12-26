"""Run engineering unit tests with optional modules allowlisted and without site initialization."""
import importlib.machinery
import importlib.util
from pathlib import Path
import sys
import sysconfig
import unittest


class EngineeringLibraries:
    """Do not add site-packages, site customizations or .pth files to the search path."""
    roots = list({sysconfig.get_path("purelib"), sysconfig.get_path("platlib")})
    allowed = {"openpyxl", "et_xmlfile", "shapely", "numpy"}

    @classmethod
    def find_spec(cls, name, path, target=None):
        if path is None and name in cls.allowed:
            return importlib.machinery.PathFinder.find_spec(name, cls.roots)
        return None


def verify_client():
    if not sys.flags.isolated or not sys.flags.no_site:
        raise RuntimeError("Run with -I -S -B -X utf8")
    for name in ("win32com", "pythoncom", "pywintypes", "comtypes"):
        if name in sys.modules or importlib.util.find_spec(name) is not None:
            raise RuntimeError(f"{name} is available in the test runtime")


if __name__ == "__main__":
    verify_client()
    sys.meta_path.append(EngineeringLibraries)
    testdir = Path(__file__).resolve().parent
    tests = unittest.defaultTestLoader.discover(str(testdir), "test_*.py")
    result = unittest.TextTestRunner(verbosity=2).run(tests)
    verify_client()
    print("No COM client package available. Isolated optional imports:",
          {k: getattr(sys.modules[k], "__version__", None) for k in sorted(EngineeringLibraries.allowed)
           if k in sys.modules})
    sys.exit(0 if result.wasSuccessful() else 1)
