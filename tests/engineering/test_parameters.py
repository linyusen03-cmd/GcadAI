"""参数支架离线演练。脚本与 Operations SDK 共用真实代码，模拟进程端点，不连接 CAD。"""

from contextlib import redirect_stdout
from copy import deepcopy
from io import StringIO
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "examples/python"), str(ROOT / "tests/host")]
from parameters import Case, check_endpoint, fixture
from parametric_frame import Frame, candidates, create_group, unique_candidate, update_group

BASE = ROOT / "sandbox/m2/offline"
PATH = BASE / "D/同名测试.dwg"


def sample(frame=Frame(), version=1):
    group = create_group(frame, dim_scale=50)
    group.update(group_etag=f"digest{version}", schema_version=1, insunits=4, space="Model",
                 version=version, count=4, document_id="new-doc")
    for i, member in enumerate(group["members"]):
        row = member.pop("entity")
        row.update(handle=f"{i+16:X}", etag=f"{i}-{version}", color_index=256, linetype="ByLayer")
        if member["id"] == "d1":
            row["measurement"] = frame.span
            row["dim_line_point"][0] = frame.x + frame.span
        member.update(actual=row, handle=row["handle"], etag=row["etag"])
    return group


def entities(group):
    return [deepcopy(m["actual"]) for m in group["members"]]


class SimulatedEndpoint:
    endpoint = "lab"

    def __init__(self, group=None):
        self.group = group
        self.previous = None
        self.writes = []
        self.revision = 0
        self.undoable = None
        self.corrupt = False

    def current(self, expected):
        return {"active": {"target": {"documentId": "new-doc", "space": "model", "expectedPath": expected},
                           "unit": "mm", "insunits": 4, "revision": self.revision, "writeEnabled": True,
                           "isReadOnly": False, "cmdActive": 0, "dbmod": int(self.revision > 0),
                           "undoRecording": True}, "blocked": False, "undoableRequestId": self.undoable}

    def call(self, action, **fields):
        if action == "capabilities":
            return {"sandboxOnly": True, "inspectionOnly": False, "protocol": 2,
                    "methods": ["create_group", "read_group", "update_group", "query_entities", "catalog"],
                    "testPaths": [str(BASE / alias / PATH.name) for alias in "ABCDEFG"]}
        args = fields["args"]
        assert args["if_revision"] == self.revision and args["document_id"] == "new-doc"
        if action == "read":
            if fields["method"] == "catalog":
                value = {"text_styles": ["Standard"], "dimension_styles": ["ISO-25"],
                         "dimension_details": [dict(name="ISO-25", current=True, text_height=2.5, linear_factor=1)]}
            elif fields["method"] == "read_group":
                value = deepcopy(self.group)
            else:
                rows = entities(self.group) if self.group else []
                if self.corrupt and self.revision:
                    rows[-1]["measurement"] = 0
                value = {"count": len(rows), "entities": rows, "next_offset": None}
            return {"revision": self.revision, "result": value}
        assert action == "validate" and args["expected_insunits"] == 4
        self.proposed = sample(Frame(span=args["parameters"]["span"]["value"]), 2 if self.group else 1)
        preview = deepcopy(self.proposed)
        preview.update(committed=False, dry_run=True, affected_count=4)
        if self.group:
            preview["group_etag"] = self.group["group_etag"]
            assert fields["method"] == "update_group"
            assert args["updates"] == update_group(self.group, span=6000)["updates"]
        else:
            assert fields["method"] == "create_group"
            assert args["members"] == create_group(dim_scale=50)["members"]
        for row in preview["members"]:
            row["expected"] = row.pop("actual")
        return {"validationId": "single-use", "revision": self.revision, "preview": preview}

    def send(self, request, verify):
        self.revision += 1
        self.writes.append(request.get("method", request["action"]))
        if request["action"] == "undo":
            assert request["referenceId"] == self.undoable
            self.group = self.previous
            data = {"verified": True, "undone": True, "referenceId": self.undoable}
            self.undoable = None
        else:
            self.previous = self.group
            self.group = self.proposed
            self.undoable = request["requestId"]
            data = {"verified": True, "changed": True,
                    "receipt": dict(self.group, plan_id=request["validationId"])}
        result = {"ok": True, "requestId": request["requestId"], "data": data, "saved": False}
        verify(result)
        return result


def run_case(client, mode, path=PATH):
    Case(client, path, lambda *_: None).run(mode)


class FrameTests(unittest.TestCase):
    def test_plain_reverse_and_ambiguity(self):
        rows = entities(sample(Frame(x=34500000, y=1200000, z=12)))
        for row in rows:
            row["start"], row["end"] = row["end"], row["start"]
        match = unique_candidate(rows)
        self.assertEqual(match["origin"], [34500000, 1200000, 12])
        self.assertEqual(match["handles"]["b1"], "12")
        rows.append(dict(rows[2], handle="9F"))
        self.assertEqual(len(candidates(rows)), 2)
        with self.assertRaises(ValueError):
            unique_candidate(rows)

    def test_bad_span_or_style_or_geometry(self):
        for index, key, bad in ((2, "layer", "other"), (2, "color_index", 7), (3, "measurement", 7000),
                                (3, "dim_style", ""), (0, "end", [1, 2000, 0]), (3, "text", "5000")):
            rows = entities(sample())
            rows[index][key] = bad
            self.assertFalse(candidates(rows), key)

    def test_height_and_span(self):
        group = sample(Frame(x=100, y=50, z=3))
        updated = update_group(group, span=6000, right_height=3456)
        parts = {row["id"]: row["set"] for row in updated["updates"]}
        self.assertEqual(parts["b1"]["end"], [6100, 3506, 3])
        self.assertEqual(parts["p2"]["end"], parts["b1"]["end"])
        self.assertEqual(parts["p2"]["start"], parts["d1"]["end"])
        self.assertEqual(parts["d1"]["dim_line_point"], [3100, -450, 3])
        self.assertEqual(group["parameters"]["span"]["value"], 5000)

    def test_manual_change_stops(self):
        group = sample()
        group["members"][0]["actual"]["end"][1] += 1
        fake = SimulatedEndpoint(group)
        with self.assertRaises(ValueError):
            run_case(fake, "reopened")
        self.assertFalse(fake.writes)

    def test_wrong_lab(self):
        cap = SimulatedEndpoint().call("capabilities")
        with self.assertRaises(ValueError):
            check_endpoint(dict(cap, testPaths=[str(PATH)]), PATH)
        for alias in ("A", "G", ".."):
            with self.assertRaises(ValueError):
                fixture("offline", 0, alias, "create")

    def test_read_only_modes(self):
        fake = SimulatedEndpoint()
        run_case(fake, "preview")
        fake.group = sample()
        with redirect_stdout(StringIO()):
            run_case(fake, "inspect", BASE / "G" / PATH.name)
        with self.assertRaises(ValueError):
            run_case(fake, "create")
        self.assertFalse(fake.writes)

    def test_fresh_d(self):
        fake = SimulatedEndpoint()
        run_case(fake, "roundtrip")
        self.assertEqual(fake.writes, ["create_group", "update_group", "undo"])
        self.assertEqual(fake.group, sample())

    def test_reopened_g(self):
        fake = SimulatedEndpoint(sample())
        run_case(fake, "reopened", BASE / "G" / PATH.name)
        self.assertEqual(fake.writes, ["update_group", "undo"])
        self.assertEqual(fake.group, sample())

    def test_failed_readback_never_undo(self):
        fake = SimulatedEndpoint(sample())
        fake.corrupt = True
        with self.assertRaises(ValueError):
            run_case(fake, "reopened")
        self.assertEqual(fake.writes, ["update_group"])


if __name__ == "__main__":
    unittest.main()
