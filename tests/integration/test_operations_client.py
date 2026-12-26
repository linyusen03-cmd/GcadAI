"""M2 方法适配离线用例。仅使用内存应答，不枚举管道。"""

from copy import deepcopy
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai import Endpoint, TransportError
from gcadai.operations import Operations, READ_METHODS, WRITE_METHODS
from gcadai.presentation import encode, pack, unpack


CREATE = "create_entities_batch"
ROWS = {"columns": ["center"], "common": {"type": "circle", "radius": 20},
        "rows": [[[2, 3, 0]], [[100, 2, 0]]]}


class MemoryClient:
    def __init__(self):
        self.endpoint = Endpoint(123, "a" * 32, True)
        self.active = {
            "target": {"sessionId": self.endpoint.session_id, "documentId": "A", "activationId": 3,
                       "space": "model", "expectedPath": r"C:\sandbox\测试.dwg"},
            "revision": 5, "insunits": 4, "unit": "mm", "writeEnabled": True,
            "isReadOnly": False, "cmdActive": 0,
        }
        self.result = {"entities": [], "count": 0}
        self.calls = []
        self.sent = []

    def current(self, expected_path):
        return {"active": deepcopy(self.active)}

    def call(self, action, **fields):
        if action == "capabilities":
            return {"methods": READ_METHODS + WRITE_METHODS}
        self.calls.append((action, fields))
        if action == "read":
            return {"result": self.result, "revision": self.active["revision"]}
        if action == "validate":
            return {"validationId": str(len(self.calls)), "preview": deepcopy(fields["args"]),
                    "revision": self.active["revision"]}
        raise AssertionError(action)

    def send(self, request, verify):
        self.sent.append(request)
        result = {"ok": True, "committed": True, "data": {"receipt": {"changed": 2}}}
        verify(result)
        return result


class OperationsTests(unittest.TestCase):
    def setUp(self):
        self.client = MemoryClient()
        self.ops = Operations(self.client)

    def test_paging_immutable_revision_and_binding(self):
        self.client.active["writeEnabled"] = False
        self.client.active["isReadOnly"] = True
        self.ops = Operations(self.client)
        self.ops.read("query_entities", {"offset": 2, "limit": 5})
        action, fields = self.client.calls[0]
        self.assertEqual(action, "read")
        self.assertEqual(fields["target"], self.client.active["target"])
        self.assertEqual(fields["args"], {"offset": 2, "limit": 5, "space": "Model",
                                          "if_revision": 5, "document_id": "A"})
        self.client.active["revision"] += 1
        with self.assertRaises(ValueError):
            self.ops.read("query_entities", {"offset": 7})
        self.assertEqual(self.client.calls[-1][1]["args"]["if_revision"], 5)
        with self.assertRaises(ValueError):
            self.ops.validate(CREATE, {"entities": ROWS})

    def test_reject_binding_overrides_wrong_method_and_space(self):
        for key in ("document_id", "space", "if_revision", "expected_insunits", "dry_run", "plan_id", "pid"):
            with self.subTest(key=key), self.assertRaises(ValueError):
                self.ops.read("catalog", {key: None})
        with self.assertRaises(ValueError):
            self.ops.read(CREATE, {})
        with self.assertRaises(ValueError):
            self.ops.validate("query_entities", {})
        self.client.active["target"]["space"] = "layout"
        with self.assertRaises(ValueError):
            Operations(self.client)
        self.assertEqual(self.client.calls, [])

    def test_lossless_compact_and_summary(self):
        rows = [{"handle": str(i), "layer": "支架组件", "color": None,
                 "value": [True, 1, 1.0, -0.0, 0.0][i % 5]} for i in range(26)]
        self.client.result = {"entities": rows, "count": 480, "next_offset": 26, "missing_in_space": ["B"]}
        compact = self.ops.read("query_entities", output="compact")["result"]
        self.assertIsInstance(compact["entities"], dict)
        self.assertIn("value", compact["entities"]["columns"])
        self.assertEqual([encode(r["value"]) for r in unpack(compact["entities"])],
                         [encode(r["value"]) for r in rows])
        self.assertEqual(unpack(compact["entities"]), rows)
        mixed = [{"layer": None}, {}]
        self.assertEqual(pack(mixed), mixed)
        summary = self.ops.read("query_entities", output="summary")["result"]
        self.assertEqual(summary["clientSummary"]["tables"]["entities"]["omitted"], 18)
        self.assertEqual(summary["next_offset"], 26)
        self.assertEqual(summary["missing_in_space"], ["B"])
        self.assertEqual(self.ops.last_read["result"]["entities"], rows)

    def test_verification_summary_shows_failures(self):
        self.client.result = {"checked": 12, "failed": 1, "results": [{"ok": True}] * 11 + [{"ok": False}]}
        args = {"checks": {"columns": ["handle"], "rows": [[str(i + 1)] for i in range(12)]}}
        result = self.ops.read("verify_entities", args, output="summary")["result"]
        self.assertEqual(self.client.calls[-1][1]["args"]["checks"][0], {"handle": "1"})
        self.assertEqual(result["clientSummary"]["tables"]["results"]["sample"], [{"ok": False}])
        self.assertEqual(result["failed"], 1)

    def test_columns_fail_before_sending(self):
        for bad in ({"columns": ["x", "x"], "rows": [[1, 2]]}, {**ROWS, "rows": [[1, 2]]},
                    {**ROWS, "common": {"center": 0}}, {**ROWS, "unexpected": False},
                    {**ROWS, "common": {"layer": "大" * 24000}}):
            with self.subTest(keys=list(bad)), self.assertRaises(ValueError):
                self.ops.validate(CREATE, {"entities": bad})
        self.assertFalse(self.client.calls)

    def test_large_repeated_field_stops_at_frame_budget(self):
        from gcadai.transport import MAX_FRAME
        with self.assertRaisesRegex(ValueError, "单帧"):
            unpack({"columns": ["position"], "common": {"text": "x" * (MAX_FRAME // 4)},
                    "rows": [[[i, 20, 0]] for i in range(5)]})

    def test_frozen_short_commit_exactly_once(self):
        rows = deepcopy(ROWS)
        args = {"entities": rows}
        plan = self.ops.validate(CREATE, args)
        rows["rows"][0][0][0] = 900
        plan["preview"]["entities"][1]["radius"] = 700
        checked = []
        reply = self.ops.apply(plan["validationId"], request_id="confirm-1", verify=checked.append)
        self.assertEqual(reply["data"]["receipt"], {"changed": 2})
        self.assertEqual(checked, [reply])
        req = self.client.sent[0]
        self.assertEqual(req["args"]["entities"], unpack(ROWS))
        self.assertEqual(req["args"]["expected_insunits"], 4)
        self.assertEqual(req["coordinates"], {"frame": "WCS", "unit": "mm", "angleUnit": "deg"})
        self.assertEqual(req["requestId"], "confirm-1")
        self.assertNotIn("operations", req)
        with self.assertRaises(ValueError):
            self.ops.apply(plan["validationId"])
        self.assertEqual(len(self.client.sent), 1)

    def test_replaced_expired_and_lost_commit(self):
        old = self.ops.validate(CREATE, {"entities": ROWS})
        new = self.ops.validate(CREATE, {"entities": ROWS})
        with self.assertRaises(ValueError):
            self.ops.apply(old["validationId"])
        with patch("gcadai.operations.time.monotonic", return_value=float("inf")), self.assertRaises(ValueError):
            self.ops.apply(new["validationId"])
        latest = self.ops.validate(CREATE, {"entities": ROWS})
        with patch.object(self.client, "send", side_effect=TransportError("模拟响应丢失")) as send:
            with self.assertRaises(TransportError):
                self.ops.apply(latest["validationId"])
            with self.assertRaises(ValueError):
                self.ops.apply(latest["validationId"])
            self.assertEqual(send.call_count, 1)

    def test_invalidations_block_commit(self):
        for key, value in (("activationId", 5), ("sessionId", "b" * 32), ("documentId", "B"),
                           ("expectedPath", r"C:\B.dwg"), ("revision", 6), ("writeEnabled", False),
                           ("insunits", 6), ("unit", "unknown"), ("isReadOnly", True)):
            with self.subTest(key=key):
                client = MemoryClient()
                ops = Operations(client)
                plan = ops.validate("update_entities_batch", {"updates": [{"handle": "A", "etag": "t"}]})
                obj = client.active["target"] if key in client.active["target"] else client.active
                obj[key] = value
                with self.assertRaises(ValueError):
                    ops.apply(plan["validationId"])
                self.assertFalse(client.sent)
