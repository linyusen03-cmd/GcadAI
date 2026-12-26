"""v2 CLI 参数、目标冻结和展示测试，禁止枚举真实端点。"""

import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai import cli


DWG = r"C:\样例\图纸.dwg"
TARGET = {"sessionId": "d" * 32, "documentId": "doc", "space": "model",
          "activationId": 8, "expectedPath": DWG}


class CliTests(unittest.TestCase):
    def setUp(self):
        self.parser = cli._parser()
        self.connect = self.enterContext(patch.object(cli.Client, "connect"))
        self.client = self.connect.return_value.__enter__.return_value
        self.client.bind.return_value = {"target": dict(TARGET), "revision": 9}
        self.client.send.side_effect = self.reply

    def reply(self, req):
        data = {}
        if req["action"] == "read":
            data = {"revision": 9, "result": {"count": 20, "space": req["args"]["space"],
                     "entities": [{"layer": "桩位参考图层", "handle": str(i + 1)} for i in range(20)]}}
        if req["action"] == "subscribe":
            data = {"documentId": "doc", "activationId": 8, "revision": 9, "sequence": 6}
        return {"version": 2, "ok": True, "channel": "dotnet", "processId": 123, "action": req["action"],
                "requestId": req["requestId"], "data": data, **req.get("target", {})}

    def invoke(self, *args):
        return cli.run(self.parser.parse_args(args))

    def test_read_compact_and_summary(self):
        for mode in ("compact", "summary"):
            out = self.invoke("read", "query_entities", "--path", DWG, "--args", '{"layers":["桩位"]}',
                              "--output", mode)
            view = out["data"]["result"]
            if mode == "compact":
                self.assertIn("columns", view["entities"])
            else:
                self.assertEqual(view["clientSummary"]["tables"]["entities"]["omitted"], 12)
            sent = self.client.send.call_args.args[0]
            self.assertEqual(sent["args"], {"layers": ["桩位"], "document_id": "doc",
                                             "space": "Model", "if_revision": 9})
            self.assertEqual(sent["target"], TARGET)
            self.assertNotIn("output", sent)

    def test_invalid_args_before_send(self):
        for raw in ('{"offset":20}', '{"k":1,"k":2}', '{"document_id":"doc"}', '[]'):
            with self.assertRaises(ValueError):
                self.invoke("read", "query_entities", "--path", DWG, "--args", raw)
        self.client.send.assert_not_called()

    def test_page_binding_revision_and_layout(self):
        active = self.client.bind.return_value
        active["target"]["space"] = "layout"
        active["layout"] = "总平图"
        first = self.invoke("read", "query_entities", "--path", DWG)
        self.assertEqual(first["data"]["result"]["space"], "总平图")
        args = ("read", "query_entities", "--binding", "prior.json", "--args", '{"offset":20}')
        with patch.object(Path, "read_text", return_value=json.dumps(first)):
            self.invoke(*args)
            self.connect.assert_called_with(pid=123, session_id=TARGET["sessionId"], timeout=12)
            active["layout"] = "图纸2"
            with self.assertRaises(ValueError):
                self.invoke(*args)
            active["revision"] += 1
            with self.assertRaises(ValueError):
                self.invoke(*args)
        self.assertEqual(self.client.send.call_count, 2)

    def test_subscription_reuses_cursor_rejects_new_activation_and_gap(self):
        old = self.invoke("subscribe", "--path", DWG)
        args = ("changes", "--binding", "old.json")
        with patch.object(Path, "read_text", return_value=json.dumps(old)):
            self.invoke(*args)
            self.assertEqual(self.client.send.call_args.args[0]["since"], 6)
            self.invoke(*args, "--since", "0")
            self.assertEqual(self.client.send.call_args.args[0]["since"], 0)
            with self.assertRaises(ValueError):
                self.invoke("--pid", "234", *args)
            self.client.bind.return_value["target"]["activationId"] += 1
            with self.assertRaises(ValueError):
                self.invoke(*args)
        old["action"] = "changes"
        old["data"]["requiresReread"] = True
        with patch.object(Path, "read_text", return_value=json.dumps(old)), self.assertRaisesRegex(ValueError, "缺口"):
            self.invoke(*args)
        self.assertEqual(self.client.send.call_count, 3)

    def test_prompt_options_and_legacy_points(self):
        self.invoke("prompt", "--path", DWG, "--kind", "twoPoints")
        self.assertNotIn("options", self.client.send.call_args.args[0])
        options = {"keywords": ["向东", "向西"], "timeout_ms": 5000}
        with patch.object(Path, "read_text", return_value=json.dumps(options)):
            self.invoke("prompt", "--path", DWG, "--kind", "keyword", "--options-file", "a.json")
        self.assertEqual(self.client.send.call_args.args[0]["options"], options)

    def test_request_status_no_ack(self):
        self.invoke("--session", TARGET["sessionId"], "request_status", "ref")
        self.assertEqual(self.client.send.call_count, 1)
        self.assertEqual(self.client.send.call_args.args[0]["action"], "request_status")
        self.client.bind.assert_not_called()
        self.client.reconcile.assert_not_called()

    def test_send_preserves_frozen_json(self):
        for stem in ("validate-circle", "apply-circle"):
            path = ROOT / "examples/json" / f"{stem}.json"
            self.invoke("send", str(path))
            self.assertEqual(self.client.send.call_args.args[0], json.loads(path.read_text(encoding="utf-8")))
        self.client.bind.assert_not_called()
