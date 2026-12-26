"""Protocol geometry conventions, including the nonzero axes in the F fixture."""

import sys
from pathlib import Path
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai.coordinates import relative, polar, to_wcs, rectangle


class Coordinates(unittest.TestCase):
    def test_ucs_grid(self):
        active = {"unit": "m", "insunits": 6, "ucs": [0, -1, 0, 10, 1, 0, 0, 20, 0, 0, 1, 3, 0, 0, 0, 1]}
        self.assertEqual(to_wcs([7, 5, -1], active), [5, 27, 2])
        with self.assertRaises(ValueError):
            to_wcs([7, 5, 0], {**active, "unit": "mm"})
        active["ucs"][0] = 0.1
        with self.assertRaises(ValueError):
            to_wcs([0, 0, 0], active)

    def test_relative_and_polar(self):
        base = [374000.123456789, 3299000.987654321, 13.75]
        self.assertEqual(relative(base, [3, 4, 0]), [374003.123456789, 3299004.987654321, 13.75])
        self.assertEqual(polar(base, 4, -90, dz=1), [base[0], base[1]-4, 14.75])
        with self.assertRaises(ValueError):
            relative([0, 0], [0, 0, 0])

    def test_native_rectangle(self):
        p = rectangle([3, 7, -2], [-1, 1, -2], layer="0")
        self.assertTrue(p["closed"])
        self.assertEqual(p["vertices"], [[3, 7, -2], [-1, 7, -2], [-1, 1, -2], [3, 1, -2]])
        with self.assertRaises(ValueError):
            rectangle([1, 0, 3], [0, 2, 0], layer="0")
