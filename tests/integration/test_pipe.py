"""Windows loopback with the production pipe and broker and an in-memory drawing only."""

import concurrent.futures
import json
import os
import subprocess
import sys
import time
import unittest
from pathlib import Path
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src" / "gcadai-python"))
from gcadai import Client, GcadError, TransportError, endpoints, make_request
from gcadai.transport import MAX_FRAME, Pipe


def line():
    return {"id": "a", "op": "line", "layer": "0", "start": [0, 0, 0], "end": [5, 6, 0]}


def payload(target):
    return {"target": target, "coordinates": {"frame": "WCS", "unit": "mm", "angleUnit": "deg"},
            "operations": [line()]}


class Loopback(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        runner = ROOT / "tests/GcadAI.Offline/bin/Release/net8.0-windows/GcadAI.Offline.dll"
        cls.proc = subprocess.Popen(
            [os.environ["GCADAI_DOTNET"], str(runner), "--serve"],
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

    def test_no_site_packages_or_com(self):
        self.assertTrue(sys.flags.no_site and sys.flags.isolated)
        self.assertFalse(any(mod in sys.modules for mod in ("pythoncom", "win32com", "pywintypes")))
        self.assertTrue(self.endpoint.test)
        self.assertTrue(self.client.call("status")["fixture"] == "fake")

    def test_reuse_and_chinese_path(self):
        for _ in range(12):
            self.assertEqual(self.client.call("status")["active"]["target"], self.target)
        self.assertEqual(self.client.call("capabilities")["maxOperations"], 32)

    def test_bad_fields_and_wrong_session(self):
        for code, request in [
            ("BAD_REQUEST", make_request("status", command="MOVE")),
            ("UNSUPPORTED", make_request("save")),
            ("STALE_SESSION", make_request("query", target={**self.target, "sessionId": "stale"})),
            ("WRONG_DOCUMENT", make_request("query", target={**self.target, "expectedPath": r"D:\rack-demo.dwg"})),
            ("BAD_GEOMETRY", make_request("validate", **{**payload(self.target),
                "operations": [{**line(), "end": [0, 0, 0]}]})),
        ]:
            with self.subTest(code=code):
                response = self.client.send(request)
                self.assertEqual(response["requestId"], request["requestId"])
                self.assertEqual(response["code"], code)
                self.assertIs(response["committed"], False)

    def test_invalid_bytes_recover_same_connection(self):
        pipe = Pipe(self.endpoint)
        self.addCleanup(pipe.close)
        for body in [b"\xff\x00", b"{", b"[]", b"null",
                     b'{"requestId":"dup","requestId":"dup","action":"status","version":1}']:
            self.assertFalse(json.loads(pipe.exchange(body, 2))["ok"])
        valid = json.dumps(make_request("status")).encode()
        self.assertTrue(json.loads(pipe.exchange(valid, 2))["ok"])

    def test_frame_bound_in_client(self):
        with self.assertRaises(ValueError):
            self.client.send(make_request("status", overflow="x" * MAX_FRAME))

    def test_preflight_single_use_and_exact_replay(self):
        fields = payload(self.target)
        pre = self.client.call("validate", **fields)
        self.assertEqual(self.client.call("query", target=self.target)["modelCount"], pre["modelCount"])
        request = make_request("apply", validationId=pre["validationId"], **fields)
        first = self.client.send(request)
        self.assertTrue(first["ok"] and first["committed"] and not first["saved"])
        self.assertEqual(first, self.client.send(request))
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
        self.assertEqual(self.client.send(req), status["result"])
        self.assertEqual(self.client.call("query", target=self.target)["modelCount"], pre["modelCount"] + 1)

    def test_cancel_via_separate_connection(self):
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
            for _ in range(8):
                with Client(self.endpoint, timeout=0.4) as duplicate:
                    self.assertEqual(duplicate.send(req)["code"], "IN_PROGRESS")
            self.assertTrue(self.client.cancel(req["requestId"])["cancelAccepted"])
            self.assertEqual(future.result(timeout=3)["code"], "CANCELLED")


if __name__ == "__main__":
    unittest.main(verbosity=2)
