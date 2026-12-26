"""协议 v2 客户端隔离测试。拦截端点枚举与通信，不接触真实宿主。"""

import json
from pathlib import Path
import sys
import unittest
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
sys.path.insert(0, str(ROOT / "scripts"))
import probe
from gcadai import Client, Endpoint, GcadError, TransportError, discover, make_request


A = r"C:\sandbox\A\同名测试.dwg"
B = r"C:\sandbox\B\同名测试.dwg"
EP = Endpoint(100, "a" * 32, True)
OTHER = Endpoint(200, "b" * 32, True)


def target(path=A, doc="A", seq=1):
    return {"sessionId": EP.session_id, "expectedPath": path, "documentId": doc,
            "space": "model", "activationId": seq}


def state(binding):
    documents = [
        {"path": path, "active": binding["expectedPath"] == path, "readOnly": True,
         "documentId": doc, "named": True} for path, doc in ((A, "A"), (B, "B"))
    ]
    return {"activeDatabasePath": binding["expectedPath"], "documents": documents,
            "active": {"target": binding, "isActive": True, "isReadOnly": True, "named": True,
                       "cmdActive": 0, "unit": "unknown", "dbmod": 1, "writeEnabled": False},
            "summary": {"currentLayer": "0", "sample": ["0"], "layerCount": 1, "currentLocked": False}}


def reply(req, data):
    return {"ok": True, "version": 2, "channel": "dotnet", "processId": EP.pid,
            "sessionId": EP.session_id, "action": req["action"], "requestId": req["requestId"],
            **req.get("target", {}), "data": data, "saved": False, "committed": False}


class ClientTests(unittest.TestCase):
    def setUp(self):
        self.data = state(target())
        self.cap = {"protocol": 2, "inspectionOnly": True, "sandboxOnly": False, "testPaths": []}
        self.sent = []
        self.history = None
        self.bad_ack = False
        self.endpoints = [EP]
        self.enterContext(patch("gcadai.client.endpoints", return_value=self.endpoints))
        tests = self

        class FakePipe:
            def __init__(self, endpoint):
                self.endpoint = endpoint

            def close(self):
                pass

            def exchange(self, body, timeout):
                if self.endpoint != EP:
                    raise EOFError("模拟独立端点故障")
                req = json.loads(body)
                tests.sent.append(req["action"])
                result = tests.handle(req)
                return json.dumps(result).encode()

        self.enterContext(patch("gcadai.client.Pipe", FakePipe))
        self.client = self.enterContext(Client(EP))

    def handle(self, req):
        if req["action"] == "capabilities":
            return reply(req, self.cap)
        if req["action"] == "apply":
            self.history = {**reply(req, {}), "committed": True, "receipt": "test-receipt"}
            raise EOFError("模拟写入成功后响应丢失")
        if req["action"] == "request_status":
            return reply(req, {"phase": "done", "historical": True, "result": self.history,
                               "referenceId": req["referenceId"]})
        if req["action"] == "acknowledge":
            return reply(req, {"received": True, "referenceId": "wrong" if self.bad_ack else req["referenceId"]})
        return reply(req, self.data)

    def test_controlled_target_requires_matching_native_activation(self):
        self.cap.update(inspectionOnly=False, controlledWrite=True, autoSave=False)
        with Client.connect() as client:
            with self.assertRaises(ValueError):
                client.call("validate", target=target(seq=5))
            self.assertEqual(self.sent, ["capabilities", "status"])
            client.call("validate", target=target())
            self.assertEqual(self.sent[-1], "validate")
            for method in ("update_shared_definition", "erase_markers"):
                with self.assertRaises(ValueError):
                    client.call("validate", target=target(), method=method)
            with self.assertRaises(ValueError):
                client.call("export_copy", target=target())
            self.assertEqual(self.sent.count("validate"), 1)

    def test_probe_readonly_layout_and_binding(self):
        self.data["active"]["target"]["space"] = "layout"
        with Client.connect() as client:
            result = probe.probe(client, A)
            self.assertTrue(result["verified"])
            with self.assertRaises(GcadError):
                client.call("query", target=result["data"]["active"]["target"])
            with self.assertRaises(GcadError):
                client.current(B)
        self.assertEqual(self.sent, ["capabilities", "status", "status", "status"])

    def test_discovery_partial_failure_no_implicit_choice(self):
        self.endpoints.insert(0, OTHER)
        found = discover()
        self.assertEqual([r["ok"] for r in found], [False, True])
        with self.assertRaises(GcadError) as caught:
            Client.connect()
        self.assertEqual(len(caught.exception.response["instances"]), 2)
        with Client.connect(pid=EP.pid, session_id=EP.session_id) as client:
            self.assertEqual(client.current()["active"]["target"], target())
        with self.assertRaises(TransportError):
            Client.connect(pid=EP.pid, session_id=OTHER.session_id)

    def test_no_document_unnamed_busy_and_path_disagreement(self):
        for change in ({"active": None}, {"activeDatabasePath": B}, {"summary": None},
                       {"documents": []}, {"documents": [*self.data["documents"], self.data["documents"][0]]},
                       {"active": {**self.data["active"], "named": False}},
                       {"active": {**self.data["active"], "cmdActive": 1}}):
            self.data = {**state(target()), **change}
            with self.subTest(change=change), self.assertRaises(GcadError) as caught:
                self.client.current()
            self.assertEqual(caught.exception.response["data"], self.data)

    def test_reconnect_preserves_binding_even_after_return_to_same_file(self):
        self.client.current()["active"]["target"]["activationId"] = 99
        self.client.reconnect()
        self.assertEqual(self.sent, ["capabilities", "status", "capabilities"])
        for binding in (target(B, "B", 2), target(seq=3), target(doc="reopened"), target(seq=99)):
            self.data = state(binding)
            with self.assertRaises(GcadError):
                self.client.current()
        self.assertEqual(self.client.rebind_current(A)["active"]["target"], target(seq=99))

    def test_legacy_or_incomplete_request_and_non_test_paths(self):
        self.cap.update(inspectionOnly=False, sandboxOnly=True, testPaths=[A])
        for seq in (None, True, 0, -1, 1.0, 2**53):
            with self.subTest(seq=seq), self.assertRaises(ValueError):
                self.client.call("query", target=target(seq=seq))
        with self.assertRaises(ValueError):
            self.client.send({**make_request("apply", target=target()), "version": 1})
        with self.assertRaises(ValueError):
            self.client.call("apply", target=target(B, "B", 2))
        self.assertEqual(self.sent, ["capabilities"])

    def test_explicitly_advertised_read_capabilities_only(self):
        self.cap["actions"] = ["read", "subscribe", "changes"]
        for action in self.cap["actions"]:
            self.assertTrue(self.client.send(make_request(action, target=target()))["ok"])
            with self.assertRaises(ValueError):
                self.client.call(action, target=target(B, "B", 2))
        with self.assertRaises(GcadError):
            self.client.call("apply", target=target())
        self.cap["actions"] = []
        self.client.reconnect()
        with self.assertRaises(GcadError):
            self.client.call("read", target=target())

    def test_lost_write_wrong_document_and_wrong_ack_do_not_unlock(self):
        self.cap.update(inspectionOnly=False, sandboxOnly=True, testPaths=[A, B])
        req = make_request("apply", target=target())
        ref = req["requestId"]
        with self.assertRaises(TransportError):
            self.client.send(req)
        self.data = state(target(B, "B", 2))
        actual = self.history
        self.history = {**actual, **target(B, "B", 2)}
        with self.assertRaises(TransportError):
            self.client.request_status(ref)
        self.history["requestId"] = "other"
        self.client.request_status("other")
        self.assertNotIn("acknowledge", self.sent)
        self.history = actual
        self.assertTrue(self.client.request_status(ref)["historical"])
        for binding in (target(B, "B", 2), target(doc="reopened", seq=3)):
            self.data = state(binding)
            self.data["documents"][0]["documentId"] = binding["documentId"]
            self.data["pendingWriteId"] = ref
            with self.assertRaises(GcadError):
                self.client.reconcile(ref, verify=lambda _: self.fail("wrong document"))
        self.assertNotIn("acknowledge", self.sent)
        self.data = state(target(seq=4))
        self.data["pendingWriteId"] = ref

        def verify(original):
            self.assertEqual(original["activationId"], 1)
            self.assertEqual(self.client.bind(A)["target"]["activationId"], 4)

        self.bad_ack = True
        with self.assertRaises(GcadError):
            self.client.reconcile(ref, verify=verify)
        with self.assertRaises(TransportError):
            self.client.rebind_current()
        with self.assertRaises(TransportError):
            self.client.send(req)
        self.bad_ack = False
        result = self.client.request_status(ref)["result"]
        self.assertTrue(result["committed"])
        self.assertEqual(result["documentId"], "A")
        self.assertNotIn("receipt", result)
        self.assertEqual(self.client.reconcile(ref, verify=verify), result)
        self.assertEqual(self.client.rebind_current()["active"]["target"]["activationId"], 4)
        self.assertEqual(self.sent.count("apply"), 1)
        self.assertEqual(self.sent.count("acknowledge"), 2)
