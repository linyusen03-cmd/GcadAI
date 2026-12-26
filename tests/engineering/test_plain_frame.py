"""离线普通支架识别与原生图元快照比较。不加载宿主，不读写 DWG。"""

from copy import deepcopy
import math
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "examples/python"))
from plain_frame import by_handle, create_pair, edit, marker, pair, verify_created, verify_edited


def fixture():
    old = [
        dict(handle="AA", type="Line", layer="M2_C", start=[3000, 0, 0], end=[3000, 500, 0]),
        dict(handle="AB", type="Circle", layer="0", center=[100, 100, 0], radius=7),
        dict(handle="AC", type="Line", layer="M2_C", start=[100, 200, 0], end=[300, 100, 0]),
    ]
    rows = deepcopy(old)
    for i, entity in enumerate(create_pair(old)["entities"]):
        row = dict(entity, handle=f"{240 + i:X}", etag=f"etag-{i}", visible=True,
                   linetype="ByLayer", color_index=256, lineweight=-1, linetype_scale=1)
        if row["type"] == "Line":
            row["length"] = math.dist(row["start"], row["end"])
        else:
            row.update(measurement=5000, text="", dim_lfac=1)
            row["dim_line_point"][0] = row["end"][0]
        rows.append(row)
    return old, rows


def changed(rows, dimension):
    side, args = edit(rows, dimension)
    after = deepcopy(rows)
    native = by_handle(after)
    handles = []
    for update in args["updates"]:
        h = update["handle"]
        row = native[h]
        if row["etag"] != update["etag"]:
            raise AssertionError("Wrong target fingerprint")
        row.update(update["set"])
        row["etag"] += "-new"
        if row["type"] == "Line":
            row["length"] = math.dist(row["start"], row["end"])
        else:
            row["measurement"] = math.dist(row["start"], row["end"])
            row["dim_line_point"][0] = row["end"][0]
        handles.append(h)
    return after, side, handles


class TestPlain(unittest.TestCase):
    def test_marker_and_non_target(self):
        old, rows = fixture()
        handles = [row["handle"] for row in rows[len(old):]]
        self.assertEqual(marker(rows), "AA")
        matched = verify_created(old, rows, handles)
        self.assertEqual(matched["left"]["handles"]["d1"], "F3")
        self.assertEqual(matched["right"]["handles"]["d1"], "F7")
        self.assertEqual([k for k in create_pair(old)], ["entities"])
        self.assertTrue(all("id" not in r and "role" not in r and "group_id" not in r
                            for r in create_pair(old)["entities"]))
        with self.assertRaises(ValueError):
            create_pair(rows)

    def test_marker_required_and_unique(self):
        old, _ = fixture()
        for bad in (old[1:], old + [dict(old[0], handle="FE")],
                    [dict(old[0], layer="M2_B")], [dict(old[0], end=[3000, 501, 0])]):
            with self.assertRaises(ValueError):
                create_pair(bad)

    def test_both_sides_and_reversed_endpoints(self):
        for target, side in (("f3", "left"), ("F7", "right")):
            _, rows = fixture()
            for row in rows[3:]:
                row["start"], row["end"] = row["end"], row["start"]
            rows.reverse()
            after, found, handles = changed(rows, target)
            self.assertEqual(found, side)
            self.assertEqual(len(handles), 3)
            match = verify_edited(rows, after, found, handles)
            self.assertEqual(match[side]["span_mm"], 6000)
            self.assertNotIn(match[side]["handles"]["p1"], handles)
            self.assertEqual(match["left" if side == "right" else "right"]["span_mm"], 5000)

    def test_missing_or_ambiguous_target(self):
        _, rows = fixture()
        for h in (None, "", "AA", "F0", "missing"):
            with self.assertRaises(ValueError):
                edit(rows, h)
        with self.assertRaises(ValueError):
            edit(rows + [dict(rows[5], handle="10")], "F3")
        with self.assertRaises(ValueError):
            edit(rows[:-1], "F3")

    def test_wrong_style_or_factor(self):
        for key, value in (("dim_scale", 1), ("dim_lfac", 2), ("text", "5000"), ("dim_style", "Other")):
            _, rows = fixture()
            rows[-1][key] = value
            with self.assertRaises(ValueError):
                pair(rows)

    def test_changed_non_targets(self):
        _, rows = fixture()
        for h in ("AA", "AB", "AC", "F0", "F4", "F5", "F6", "F7"):
            after, side, handles = changed(rows, "F3")
            by_handle(after)[h]["etag"] = "unexpected"
            with self.assertRaises(ValueError):
                verify_edited(rows, after, side, handles)

    def test_wrong_receipt_or_incomplete_dimension(self):
        _, rows = fixture()
        after, side, handles = changed(rows, "F7")
        with self.assertRaises(ValueError):
            verify_edited(rows, after, side, handles[:2])
        by_handle(after)["F7"]["measurement"] = 5000
        with self.assertRaises(ValueError):
            verify_edited(rows, after, side, handles)


if __name__ == "__main__":
    unittest.main()
