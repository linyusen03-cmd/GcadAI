"""标准输入输出子进程与内存工具测试。不会枚举或连接 CAD 管道。"""

import json
from pathlib import Path
import subprocess
import sys
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
ADAPTER = ROOT / "adapters/gcadai-mcp"
sys.path.insert(0, str(ADAPTER))
from server import Adapter, Server, VERSIONS
from gcadai import Endpoint, TransportError
from gcadai.operations import READ_METHODS, WRITE_METHODS
from tools_v2 import ARGS, WRITES


def message(ref, method, **params):
    return {"id": ref, "method": method, "jsonrpc": "2.0", "params": params}


INIT = message(1, "initialize", protocolVersion=VERSIONS[0], capabilities={},
               clientInfo={"name": "offline", "version": "1"})
READY = {"jsonrpc": "2.0", "method": "notifications/initialized"}
PATH = r"C:\sandbox\测试.dwg"
EP = Endpoint(22, "c" * 32, True)
SCOPE = (EP.pid, EP.session_id, PATH)
BINDING = {"pid": EP.pid, "session_id": EP.session_id, "document_id": "A", "expected_path": PATH,
           "activation_id": 1, "if_revision": 0, "expected_insunits": 4}


class Protocol(unittest.TestCase):
    def test_real_stdio(self):
        rows = [INIT, READY, message(2, "ping"), message(3, "tools/list"),
                message(4, "tools/call", name=WRITES[0], arguments=BINDING),
                message(5, "tools/call", name="save"), message(6, "unknown"),
                message(3, "tools/list")]
        lines = [json.dumps(r, ensure_ascii=False) for r in rows]
        lines.extend(["{", '{"id":0,"id":1}', '{"number":1e999}', "x" * 1048600,
                      json.dumps(message(7, "ping"))])
        proc = subprocess.run([sys.executable, "-I", "-S", "-B", "-X", "utf8", str(ADAPTER / "server.py")],
                              input=("\n".join(lines) + "\n").encode(), capture_output=True, timeout=15, check=True)
        self.assertEqual(proc.stderr, b"")
        out = [json.loads(line) for line in proc.stdout.splitlines()]
        self.assertEqual(out[0]["result"]["protocolVersion"], VERSIONS[0])
        self.assertEqual(out[1]["result"], {})
        tools = out[2]["result"]["tools"]
        self.assertEqual(len(tools), 8)
        self.assertEqual({t["name"] for t in tools}, set(ARGS))
        self.assertTrue(all(t["inputSchema"]["type"] == "object" for t in tools))
        self.assertEqual(out[3]["result"]["structuredContent"]["code"], "READ_ONLY")
        self.assertTrue(out[3]["result"]["isError"])
        self.assertEqual([r["error"]["code"] for r in out[4:-1]],
                         [-32602, -32601, -32600, -32700, -32700, -32700, -32600])
        self.assertEqual(out[-1]["id"], 7)

    def test_negotiation_and_notifications(self):
        server = Server(Adapter())
        self.assertIn("error", server.handle(message(0, "tools/list")))
        init = message(1, "initialize", **{**INIT["params"], "protocolVersion": "other"})
        self.assertEqual(server.handle(init)["result"]["protocolVersion"], VERSIONS[0])
        self.assertIn("error", server.handle(message(2, "tools/list")))
        self.assertIsNone(server.handle(READY))
        self.assertIsNone(server.handle({**READY, "method": "tools/call", "params": {"name": "ping"}}))
        self.assertIn("result", server.handle(message(3, "tools/list")))


class Fake:
    def __init__(self):
        self.endpoint = EP
        self.sent = []
        self.active = {"target": {"expectedPath": PATH, "activationId": 1, "sessionId": EP.session_id,
                                  "documentId": "A", "space": "model"}, "unit": "mm", "insunits": 4,
                       "revision": 0, "cmdActive": 0, "isReadOnly": False, "writeEnabled": True}
        self.cap = {"methods": READ_METHODS + WRITE_METHODS, "testPaths": [PATH], "sandboxOnly": True,
                    "actions": ["validate", "apply", "read"], "inspectionOnly": False, "blocked": False}
        self.drop = False

    def __enter__(self):
        return self

    def __exit__(self, *args):
        pass

    def reconnect(self):
        return self.cap

    def current(self, path):
        return {"active": self.active, "summary": {"currentLayer": "0"}, "activeDatabasePath": PATH}

    def call(self, action, **fields):
        if action == "capabilities":
            return self.cap
        if action == "read":
            return {"revision": 0, "result": {"entities": [
                {"handle": str(k), "layer": "很长的图层名"} for k in range(20)]}}
        if action == "validate":
            return {"revision": 0, "validationId": "plan", "preview": fields["args"]}
        raise AssertionError(action)

    def send(self, request, verify):
        self.sent.append(request)
        if self.drop:
            raise TransportError("模拟断开", request["requestId"], EP.session_id)
        count = len(request["args"].get("entities", ["A"]))
        handles = ["A"] if count == 1 else [format(i + 1, "X") for i in range(count)]
        reply = {"ok": True, "committed": True, "requestId": request["requestId"],
                 "data": {"receipt": {"handles": handles, "document_id": "A", "count": count,
                                      "space": "Model", "committed": True}}}
        verify(reply)
        return reply


class Tools(unittest.TestCase):
    def setUp(self):
        self.client = Fake()
        self.connect = self.enterContext(patch("tools_v2.Client.connect", return_value=self.client))
        self.server = Server(Adapter(SCOPE))
        self.args = {**BINDING, "updates": {"columns": ["handle", "etag", "set"],
                     "rows": [["A", "original", {"color_index": 3}]]}}
        self.commit = {**BINDING, "dry_run": False, "reuse_plan": True, "plan_id": "plan"}

    def invoke(self, name, args):
        return self.server.invoke(name, args)["structuredContent"]

    def test_binding_and_projection(self):
        self.assertEqual(self.invoke("get_active_document", {})["binding"], BINDING)
        for mode in ("compact", "summary"):
            data = self.invoke("query_entities", {**BINDING, "output": mode})
            self.assertIn("clientSummary" if mode == "summary" else "entities", data["result"])
        for key, value in (("if_revision", 1), ("activation_id", 2), ("document_id", "B"),
                           ("expected_insunits", True), ("expected_path", "other")):
            self.assertIn("code", self.invoke("query_entities", {**BINDING, key: value}))

    def test_restricted_by_both_scopes_and_etag(self):
        self.assertIn("code", self.invoke(WRITES[1], {**self.args, "pid": 23}))
        self.assertIn("code", self.invoke(WRITES[1], {**self.args, "updates": [{"handle": "A"}]}))
        self.connect.assert_not_called()
        self.client.cap["testPaths"] = []
        self.assertIn("code", self.invoke(WRITES[1], self.args))
        self.assertFalse(self.client.sent)

    def test_controlled_adapter_requires_matching_mode(self):
        self.server = Server(Adapter(controlled=True))
        self.assertIn("code", self.invoke(WRITES[1], self.args))
        self.client.cap.update(sandboxOnly=False, controlledWrite=True, autoSave=False, testPaths=[])
        pre = self.invoke(WRITES[1], self.args)
        self.assertTrue(pre["dry_run"])
        self.assertFalse(self.client.sent)

    def test_exact_plan_once(self):
        pre = self.invoke(WRITES[1], self.args)
        self.args["updates"]["rows"][0][-1]["color_index"] = 7
        for args in ({**self.commit, "plan_id": "unknown"}, {**self.commit, "activation_id": 3},
                     {**self.commit, "updates": self.args["updates"]}):
            self.assertIn("code", self.invoke(WRITES[1], args))
        self.assertIn("code", self.invoke(WRITES[0], self.commit))
        result = self.invoke(WRITES[1], self.commit)
        self.assertEqual(result["requestId"], pre["requestId"])
        self.assertIn("code", self.invoke(WRITES[1], self.commit))
        self.assertEqual(len(self.client.sent), 1)
        self.assertEqual(self.client.sent[0]["args"]["updates"][0]["set"]["color_index"], 3)

    def test_new_activation_invalidates(self):
        self.invoke(WRITES[1], self.args)
        self.client.active["target"]["activationId"] += 1
        self.assertIn("code", self.invoke(WRITES[1], self.commit))
        self.assertFalse(self.client.sent)
        self.assertIsNone(self.server.adapter.uncertain)

    def test_summary_does_not_shorten_preview(self):
        items = [{"type": "Circle", "layer": "0", "center": [i, 0, 0], "radius": 1} for i in range(10)]
        pre = self.invoke(WRITES[0], {**BINDING, "entities": items, "output": "summary"})
        self.assertEqual(len(pre["preview"]["entities"]), 10)
        result = self.invoke(WRITES[0], {**self.commit, "output": "summary"})
        self.assertEqual(result["data"]["receipt"]["handles_omitted"], 2)

    def test_lost_response_freezes_writes(self):
        pre = self.invoke(WRITES[1], self.args)
        self.client.drop = True
        result = self.invoke(WRITES[1], self.commit)
        self.assertEqual(result["pendingRequestId"], pre["requestId"])
        self.assertEqual(self.invoke(WRITES[1], self.args)["code"], "UNCERTAIN")
        self.assertEqual(len(self.client.sent), 1)
