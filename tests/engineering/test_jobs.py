"""工程离线样例与 SDK 绑定测试，不连接 CAD。"""

import csv
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "examples/engineering"))
from offline import BOOK, COLUMNS, run
from gcadai import Endpoint
from gcadai.operations import READ_METHODS, WRITE_METHODS
from gcad_engineering.session import Drawing
from gcad_engineering.changes import preview_changes
from gcad_engineering.geometry import centers, station_points
from gcad_engineering.piles import apply_piles, delivery, preview_piles, read_locations, reject_duplicates
from gcad_engineering.selection import preview_move
from gcad_engineering.workbooks import digest


class Fake:
    def __init__(self):
        self.endpoint = Endpoint(123, "a" * 32, True)
        self.target = {"expectedPath": r"C:\sandbox\桩位.dwg", "sessionId": "a" * 32,
                       "documentId": "A", "activationId": 1, "space": "model"}
        self.revision = 1
        self.args = []
        self.sent = []
        self.selection_changed = False
        self.rows = []
        self.fail_check = False

    def current(self, path):
        return {"active": {"target": self.target, "revision": self.revision, "insunits": 4, "unit": "mm",
                           "cmdActive": 0, "isReadOnly": False, "writeEnabled": True}}

    def call(self, action, **fields):
        if action == "capabilities":
            return {"methods": READ_METHODS + WRITE_METHODS}
        self.args.append(fields)
        args = fields["args"]
        result = {"space": "Model", "insunits": 4, "document_id": "A"}
        if action == "validate":
            return {"validationId": "plan", "preview": args, "revision": self.revision}
        if fields["method"] == "get_layers":
            result["layers"] = [{"name": "桩位", "locked": False}]
        elif fields["method"] == "get_selection":
            n = args["offset"]
            result.update(selection_id="b" if n and self.selection_changed else "a", selection_status="OK",
                          entities=[{"handle": str(n + 1), "layer": "桩位", "etag": "v1"}],
                          count=2, offset=n, next_offset=None if n else 1)
        elif fields["method"] == "query_entities":
            result.update(entities=self.rows, count=len(self.rows), offset=0, next_offset=None)
        elif fields["method"] == "verify_entities":
            result.update(ok=not self.fail_check, checked=len(args["checks"]), failed=int(self.fail_check), results=[])
        else:
            raise AssertionError(action)
        return {"result": result, "revision": self.revision}

    def send(self, request, *, verify):
        self.sent.append(request)
        self.revision += 1
        reply = {"ok": True, "data": {"receipt": {"handles": ["A", "B", "C"]}}}
        verify(reply)
        return reply


class Jobs(unittest.TestCase):
    def setUp(self):
        self.client = Fake()
        self.drawing = Drawing(self.client)

    def plan(self):
        return preview_piles(self.drawing, BOOK, layer="桩位", radius_m=0.12, tolerance=0.01, **COLUMNS)

    def test_offline(self):
        before = digest(BOOK)
        report = run()
        self.assertEqual(before, digest(BOOK))
        first = report["piles"]["rows"][0]
        self.assertEqual([first[k] for k in ("x", "y", "z", "slope_deg")], [12875, -2250, 3500, -10])
        self.assertEqual(report["piles"]["duplicate_ids"], {"001": ["桩位!2", "桩位!5"]})
        self.assertEqual(report["piles"]["missing_slopes"], ["桩位!4"])
        self.assertEqual(report["piles"]["blank_rows"], ["桩位!3"])
        self.assertEqual([row["row"] for row in report["piles"]["rows"]], [2, 4, 5])
        self.assertEqual(report["regions"]["by_status"], {"match": 1, "review_geometry": 1})
        vertices = list(csv.DictReader(report["vertices_csv"].splitlines()))
        self.assertEqual([v["number"] for v in vertices], list("123456"))
        self.assertEqual(report["text_proposals"][-1]["position"], [10.2, 20.4, 4])
        self.assertEqual([r["status"] for r in report["supports"]], ["unique", "conflict", "disconnected"])

    def test_axis_z_units_and_duplicate_coordinates(self):
        for changes in ({"x_column": None, "constant_z": 0, "z_column": None},
                        {"z_column": None}, {"source_unit": "ft"}, {"x_column": "B"}):
            with self.assertRaises(ValueError):
                read_locations(BOOK, drawing_insunits=4, **{**COLUMNS, **changes})
        rows = read_locations(BOOK, drawing_insunits=4, **COLUMNS)
        with self.assertRaises(ValueError):
            delivery(rows, drawing_insunits=6)
        with self.assertRaisesRegex(ValueError, "桩位!2"):
            reject_duplicates(rows, 5, [(12878, -2246, "existing")])

    def test_pile_plan_verify(self):
        plan = self.plan()
        self.assertFalse(self.client.sent)
        apply_piles(self.drawing, plan, workbook=BOOK, request_id="r1")
        args = self.client.sent[0]["args"]
        self.assertEqual(args["entities"][0]["center"], [12875, -2250, 3500])
        self.assertEqual(args["entities"][0]["radius"], 120)
        self.assertEqual(self.client.args[-1]["method"], "verify_entities")
        self.assertEqual(self.client.args[-1]["args"]["if_revision"], 2)
        with self.assertRaises(ValueError):
            apply_piles(self.drawing, plan, workbook=BOOK, request_id="r2")

    def test_changed_workbook(self):
        plan = self.plan()
        with patch("gcad_engineering.piles.workbook_digest", return_value="changed"), self.assertRaises(ValueError):
            apply_piles(self.drawing, plan, workbook=BOOK, request_id="r1")
        self.assertFalse(self.client.sent)

    def test_readback_difference_stops(self):
        self.client.fail_check = True
        with self.assertRaisesRegex(ValueError, "独立回读"):
            apply_piles(self.drawing, self.plan(), workbook=BOOK, request_id="r1")

    def test_selection_and_stale_page(self):
        params = dict(delta=[3, -7], expected_count=2, expected_insunits=4)
        plan = preview_move(self.drawing, **params)
        self.assertEqual(self.client.args[1]["args"]["selection_id"], "a")
        self.assertEqual(plan["selection"]["handles"], ["1", "2"])
        self.assertEqual(plan["preview"]["updates"][1]["set"]["delta"], [3, -7, 0.0])
        self.client.selection_changed = True
        with self.assertRaisesRegex(ValueError, "预选集"):
            preview_move(self.drawing, **params)
        self.assertFalse(self.client.sent)

    def test_single_reference_attributes(self):
        self.client.rows = [{"handle": "B1", "etag": "e", "attributes": [{"tag": "容量", "text": "10"}]}]
        changes = [{"handle": "B1", "before": {"attributes": {"容量": "10"}},
                    "after": {"attributes": {"容量": "12"}}}]
        with self.assertRaises(ValueError):
            preview_changes(self.drawing, changes, allowed_handles=["B2"])
        result = preview_changes(self.drawing, changes, allowed_handles=["B1"])
        self.assertEqual(result["preview"]["updates"][0]["etag"], "e")
        changes[0]["before"]["attributes"]["容量"] = "11"
        with self.assertRaises(ValueError):
            preview_changes(self.drawing, changes, allowed_handles=["B1"])

    def test_rectangle_centers_and_3d_route(self):
        rect = {"type": "Polyline", "handle": "1", "closed": True, "bulges": [0] * 4,
                "vertices": [[0, 0, 5], [2, 0, 5], [2, 4, 5], [0, 4, 5]]}
        result = centers([rect, {**rect, "bulges": [1, 0, 0, 0]}], tolerance=1e-8)
        self.assertEqual(result[0]["y"], 2)
        self.assertIn("error", result[1])
        route = {"type": "Line", "handle": "3", "start": [0, 1, 0], "end": [3, 1, 4]}
        self.assertEqual(station_points(route, [0, 2.5, 5])[1]["position"], [1.5, 1, 2])
        with self.assertRaises(ValueError):
            station_points(route, [2, 2])
