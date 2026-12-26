"""Windows loopback with the production pipe and broker and an in-memory drawing only."""

import concurrent.futures
import json
import os
import subprocess
import sys
import time
import unittest
from unittest.mock import patch
from pathlib import Path
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src" / "gcadai-python"))
sys.path.insert(0, str(ROOT / "examples/python"))
sys.path.insert(0, str(ROOT / "scripts"))
import rack
import probe
from gcadai import Client, GcadError, TransportError, endpoints, make_request
from gcadai.transport import MAX_FRAME, Pipe


def line():
    return {"id": "a", "op": "line", "layer": "0", "start": [0, 0, 0], "end": [5, 6, 0]}


def payload(target):
    return {"target": target, "coordinates": {"frame": "WCS", "unit": "mm", "angleUnit": "deg"},
            "operations": [line()]}


class PipeCase(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        runner = ROOT / "tests/GcadAI.Offline/bin/Release/net8.0-windows/GcadAI.Offline.dll"
        cls.proc = subprocess.Popen(
            [os.environ["GCADAI_TEST_RUNTIME"], str(runner), "--serve"],
            cwd=ROOT, stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8",
        )
        cls.addClassCleanup(cls.stop)
        name = cls.proc.stdout.readline().strip()
        for _ in range(100):
            for endpoint in endpoints(test=True):
                if endpoint.pid == cls.proc.pid and endpoint.path.endswith(name):
                    cls.endpoint = endpoint
                    return
            time.sleep(0.025)
        raise RuntimeError("未发现离线测试管道")

    @classmethod
    def stop(cls):
        cls.proc.communicate("stop\n", timeout=10)
        if cls.proc.returncode:
            raise RuntimeError("离线测试进程退出异常")

    def setUp(self):
        self.client = Client(self.endpoint, timeout=4)
        self.addCleanup(self.client.close)
        self.target = self.client.bind(ROOT / "sandbox/rack-demo.dwg")["target"]

    def verify_line(self, client, original):
        handle = original["data"]["results"][0]["handle"]
        entity = client.call("verify", target=self.target, handles=[handle])["entities"][0]
        self.assertEqual((entity["handle"], entity["start"], entity["end"]), (handle, [0, 0, 0], [5, 6, 0]))


class Loopback(PipeCase):
    def test_no_site_packages_or_com(self):
        self.assertTrue(sys.flags.no_site and sys.flags.isolated)
        self.assertFalse(any(mod in sys.modules for mod in ("pythoncom", "win32com", "pywintypes")))
        self.assertTrue(self.endpoint.test)
        self.assertTrue(self.client.call("status")["fixture"] == "fake")

    def test_reuse_and_chinese_path(self):
        for _ in range(12):
            self.assertEqual(self.client.call("status")["active"]["target"], self.target)
        self.assertEqual(self.client.call("capabilities")["maxOperations"], 32)

    def test_probe_limits_its_action_set(self):
        with patch.object(self.client, "send", wraps=self.client.send) as sent:
            result = probe.probe(self.client, ROOT / "sandbox/rack-demo.dwg")
        self.assertEqual([c.args[0]["action"] for c in sent.call_args_list], ["status", "status"])
        self.assertTrue(result["verified"])
        self.assertEqual(result["data"]["active"]["target"], self.target)
        with self.assertRaises(GcadError):
            probe.probe(self.client, ROOT / "elsewhere/rack-demo.dwg")

    def test_bad_fields_and_wrong_session(self):
        # 越过 SDK 的本地保护，直接验证离线服务也独立拒绝无效请求。
        pipe = Pipe(self.endpoint)
        self.addCleanup(pipe.close)
        for code, request in [
            ("BAD_REQUEST", make_request("status", command="MOVE")),
            ("UNSUPPORTED", make_request("save")),
            ("STALE_SESSION", make_request("query", target={**self.target, "sessionId": "stale"})),
            ("WRONG_DOCUMENT", make_request("query", target={**self.target, "expectedPath": r"D:\rack-demo.dwg"})),
            ("BAD_GEOMETRY", make_request("validate", **{**payload(self.target),
                "operations": [{**line(), "end": [0, 0, 0]}]})),
        ]:
            with self.subTest(code=code):
                response = json.loads(pipe.exchange(json.dumps(request).encode(), 3))
                self.assertEqual(response["requestId"], request["requestId"])
                self.assertEqual(response["code"], code)
                self.assertIs(response["committed"], False)

    def test_complete_example_in_memory(self):
        # A separate test host gives this demonstration a known empty baseline.
        runner = ROOT / "tests/GcadAI.Offline/bin/Release/net8.0-windows/GcadAI.Offline.dll"
        proc = subprocess.Popen(
            [os.environ["GCADAI_TEST_RUNTIME"], str(runner), "--serve"], cwd=ROOT,
            stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8",
        )
        try:
            name = proc.stdout.readline().strip()
            for _ in range(100):
                match = [ep for ep in endpoints(test=True) if ep.pid == proc.pid and ep.path.endswith(name)]
                if match:
                    break
                time.sleep(0.025)
            directory = ROOT / "artifacts" / "example-tests" / uuid4().hex
            with Client(match[0]) as client:
                plan = rack.execute(client, "draw", origin=[100, 200])
                self.assertEqual(plan["preflight"]["operationCount"], 4)
                self.assertFalse(directory.exists())
                first = rack.execute(client, "draw", origin=[100, 200], apply=True, directory=directory)
                self.assertEqual(first["modelCount"], 4)
                with self.assertRaises(ValueError):
                    rack.execute(client, "draw", origin=[100, 200], apply=True, directory=directory)
                changed = rack.execute(client, "raise", source=first["requestId"], height=3700,
                                       apply=True, directory=directory)
                self.assertEqual(changed["roles"], first["roles"])
                verified = rack.execute(client, "check", source=changed["requestId"], directory=directory)
                self.assertEqual(verified["entities"]["p2"]["end"], [5100, 3900, 0])
                self.assertEqual(verified["entities"]["b1"]["end"], [5100, 3900, 0])
                self.assertEqual(verified["entities"]["d1"]["measurement"], 5000)
                with self.assertRaises(ValueError):
                    rack.execute(client, "after-undo", source=changed["requestId"], directory=directory)
                with self.assertRaises(ValueError):
                    rack.execute(client, "raise", source=first["requestId"], apply=True, directory=directory)
                target = client.bind(rack.DWG)["target"]
                old = client.send(make_request("undo", referenceId=first["requestId"], target=target))
                self.assertEqual(old["code"], "STALE_UNDO")
                undo = make_request("undo", referenceId=changed["requestId"], target=target)
                restored = client.send(undo)
                self.assertTrue(restored["data"]["undone"])
                self.assertEqual({**restored, "replayed": True}, client.send(undo))
                check = rack.execute(client, "after-undo", source=changed["requestId"], directory=directory)
                self.assertTrue(check["matchesBefore"])
                self.assertTrue(rack.execute(client, "check", source=first["requestId"],
                                             directory=directory)["matchesAfter"])
        finally:
            proc.communicate("stop\\n", timeout=10)
        self.assertEqual(proc.returncode, 0)

    def test_invalid_bytes_recover_same_connection(self):
        pipe = Pipe(self.endpoint)
        self.addCleanup(pipe.close)
        for body in [b"\xff\x00", b"{", b"[]", b"null",
                     b'{"requestId":"dup","requestId":"dup","action":"status","version":2}']:
            self.assertFalse(json.loads(pipe.exchange(body, 2))["ok"])
        valid = json.dumps(make_request("status")).encode()
        self.assertTrue(json.loads(pipe.exchange(valid, 2))["ok"])

    def test_frame_bound_in_client(self):
        with self.assertRaises(ValueError):
            self.client.send(make_request("status", overflow="x" * MAX_FRAME))

    def test_burst_reconnect_does_not_replay_operations(self):
        for _ in range(20):
            with Client(self.endpoint, timeout=2) as client:
                self.assertTrue(client.call("capabilities")["sandboxOnly"])

    def test_preflight_single_use_and_exact_replay(self):
        fields = payload(self.target)
        pre = self.client.call("validate", **fields)
        self.assertEqual(self.client.call("query", target=self.target)["modelCount"], pre["modelCount"])
        request = make_request("apply", validationId=pre["validationId"], **fields)
        first = self.client.send(request)
        self.assertTrue(first["ok"] and first["committed"] and not first["saved"])
        self.assertEqual({**first, "replayed": True}, self.client.send(request))
        self.assertEqual(self.client.send({**request, "validationId": "other"})["code"], "ID_CONFLICT")
        self.assertEqual(self.client.send({**request, "requestId": uuid4().hex})["code"], "STALE_PLAN")
        found = self.client.call("verify", target=self.target, handles=[first["data"]["results"][0]["handle"]])
        self.assertEqual(found["modelCount"], pre["modelCount"] + 1)
        self.assertEqual(found["entities"][0]["end"], [5, 6, 0])

    def test_timeout_after_commit_query_original_id(self):
        fields = payload(self.target)
        pre = self.client.call("validate", **fields)
        req = make_request("apply", request_id="slow-" + uuid4().hex,
                           validationId=pre["validationId"], **fields)
        with self.assertRaises(TransportError) as caught:
            self.client.send(req, timeout=0.1)
        self.assertEqual(caught.exception.request_id, req["requestId"])
        with self.assertRaises(TransportError):
            self.client.call("validate", **fields)
        for _ in range(100):
            status = self.client.request_status(req["requestId"])
            if status["phase"] == "done":
                break
            time.sleep(0.02)
        self.assertTrue(status["result"]["committed"])
        self.assertTrue(status["historical"])
        self.assertEqual(self.client.call("capabilities")["pendingWriteId"], req["requestId"])
        self.assertEqual(self.client.reconcile(req["requestId"], verify=lambda r: self.verify_line(self.client, r)),
                         status["result"])
        self.assertEqual(self.client.send(req), {**status["result"], "replayed": True})
        self.assertEqual(self.client.call("query", target=self.target)["modelCount"], pre["modelCount"] + 1)

    def test_new_client_cannot_bypass_lost_write_receipt(self):
        fields = payload(self.target)
        pre = self.client.call("validate", **fields)
        req = make_request("apply", validationId=pre["validationId"], **fields)
        direct = Pipe(self.endpoint)
        self.addCleanup(direct.close)
        first = json.loads(direct.exchange(json.dumps(req).encode(), 3))
        self.assertTrue(first["committed"])
        self.assertTrue(first.pop("receipt"))
        # A status response may also be lost. Receiving the request is not a receipt.
        poll = make_request("request_status", sessionId=self.endpoint.session_id, referenceId=req["requestId"])
        direct.exchange(json.dumps(poll).encode(), 3)
        direct.close()
        with Client(self.endpoint) as new:
            self.assertEqual(new.send(make_request("acknowledge", sessionId=self.endpoint.session_id,
                referenceId=req["requestId"], receipt="wrong"))["code"], "BAD_RECEIPT")
            self.assertEqual(new.call("capabilities")["pendingWriteId"], req["requestId"])
            self.assertEqual(new.send(make_request("validate", **fields))["code"], "RECEIPT_PENDING")
            self.assertEqual(new.request_status(req["requestId"])["result"], first)
            self.assertEqual(new.send(req), {**first, "replayed": True})
            self.assertEqual(self.client.call("capabilities")["pendingWriteId"], req["requestId"])
            declined = make_request("apply", validationId=pre["validationId"], **fields)
            rejection = new.send(declined)
            self.assertEqual(rejection["code"], "RECEIPT_PENDING")
            self.assertEqual(new.reconcile(req["requestId"], verify=lambda r: self.verify_line(new, r)), first)
            self.assertIsNone(new.call("capabilities")["pendingWriteId"])
            self.assertEqual(new.send(declined), {**rejection, "replayed": True})
            self.assertEqual(new.call("validate", **fields)["modelCount"], pre["modelCount"] + 1)

    def test_cancel_via_separate_connection(self):
        fields = payload(self.target)
        pre = self.client.call("validate", **fields)
        blocked = make_request("apply", validationId=pre["validationId"], **fields)
        req = make_request("prompt", target=self.target, kind="point")
        with Client(self.endpoint) as other, concurrent.futures.ThreadPoolExecutor(1) as pool:
            future = pool.submit(other.send, req)
            for _ in range(60):
                try:
                    if self.client.request_status(req["requestId"])["phase"] == "running":
                        break
                except GcadError as e:
                    self.assertEqual(e.response["code"], "UNKNOWN_REQUEST")
                time.sleep(0.01)
            refusal = self.client.send(blocked)
            self.assertEqual(refusal["code"], "BUSY")
            with Client(self.endpoint, timeout=0.4) as duplicate:
                for _ in range(8):
                    self.assertEqual(duplicate.send(req)["code"], "IN_PROGRESS")
            self.assertTrue(self.client.cancel(req["requestId"])["cancelAccepted"])
            self.assertEqual(future.result(timeout=3)["code"], "CANCELLED")
            self.assertEqual(self.client.send(blocked), {**refusal, "replayed": True})
            self.assertEqual(self.client.call("query", target=self.target)["modelCount"], pre["modelCount"])


class BlockedLoopback(PipeCase):
    """A failed independent readback stops this separate process permanently."""

    def test_client_check_failure_holds_receipt(self):
        def mismatch(reply):
            raise ValueError("simulated disagreement")

        fields = payload(self.target)
        pre = self.client.call("validate", **fields)
        req = make_request("apply", validationId=pre["validationId"], **fields)
        reply = self.client.send(req, verify=mismatch)
        self.assertTrue(reply["committed"])
        self.assertEqual(reply["code"], "CLIENT_CHECK_FAILED")
        ref = req["requestId"]
        with Client(self.endpoint) as other:
            historical = self.client.request_status(ref)
            self.assertEqual(historical, other.request_status(ref))
            self.assertNotIn("receipt", historical["result"])
            self.assertEqual(other.send(req), {**historical["result"], "replayed": True})
            self.assertTrue(other.call("capabilities")["blocked"])
            self.assertEqual(other.send(make_request("validate", **fields))["code"], "WRITE_BLOCKED")
            with self.assertRaises(GcadError):
                other.reconcile(ref, verify=lambda r: self.verify_line(other, r))
            raw = Pipe(self.endpoint)
            self.addCleanup(raw.close)
            poll = make_request("request_status", sessionId=self.endpoint.session_id, referenceId=ref)
            history = json.loads(raw.exchange(json.dumps(poll).encode(), 3))
            ack = make_request("acknowledge", sessionId=self.endpoint.session_id, referenceId=ref,
                               receipt=history["data"]["result"]["receipt"])
            self.assertEqual(other.send(ack)["code"], "WRITE_BLOCKED")
            self.assertEqual(other.call("capabilities")["pendingWriteId"], ref)
        self.assertEqual(self.client.call("query", target=self.target)["modelCount"], pre["modelCount"] + 1)


if __name__ == "__main__":
    unittest.main(verbosity=2)
