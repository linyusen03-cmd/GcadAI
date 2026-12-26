"""Opt-in M2 multi-document tests. Starts no application, accepts only a running Lab sandbox."""

import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src" / "gcadai-python"))
from gcadai import Client, make_request
from gcadai.transport import Pipe


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


class Case:
    def __init__(self, run, pid, session, output):
        self.base = ROOT / "sandbox" / "m2" / run
        require(self.base.resolve(strict=True) == self.base, "Unexpected test directory")
        ready = json.loads((self.base / "lab" / "ready.json").read_text(encoding="utf-8"))
        require(ready["pid"] == pid, "Lab process mismatch")
        self.run = run
        self.pid = pid
        self.session = session
        self.out = output
        self.cad = Client.connect(pid=pid, session_id=session)
        cap = self.cad.call("capabilities")
        self.log("capabilities", cap)
        require(cap["sandboxOnly"] and not cap["inspectionOnly"] and cap["protocol"] == 2, "Require v2 Lab")
        require(any({self.path(k) for k in group} == set(cap["testPaths"])
                    for group in ("ABCD", "ABCDEF", "ABCDEFG")), "Wrong allowlist")

    def log(self, stage, value):
        self.out.write(json.dumps({"time": time.time(), "stage": stage, "data": value},
                                  ensure_ascii=False, allow_nan=False) + "\n")
        self.out.flush()

    def path(self, alias):
        return str(self.base / alias / "同名测试.dwg")

    def lab(self, action, alias=None):
        cmd = [sys.executable, "-I", "-B", "-S", "-X", "utf8", str(ROOT / "tests/GcadAI.Lab/lab.py"),
               self.run, action]
        if alias:
            cmd.append(alias)
        p = subprocess.run(cmd, capture_output=True, encoding="utf-8", timeout=20)
        require(p.stdout, f"No Lab receipt, check the original request: {p.stderr[-300:]}")
        result = json.loads(p.stdout)
        self.log("lab." + action, result)
        require(p.returncode == 0 and result["ok"], f"Lab {action} {alias}: {result}")
        return result["result"]

    def expect(self, alias, *, empty=False):
        state = self.cad.rebind_current(self.path(alias))
        self.log("status", state)
        a = state["active"]
        target = a["target"]
        require(a["unit"] == "mm" and a["cmdActive"] == 0 and not a["isReadOnly"]
                and target["space"] == "model" and not state["blocked"], "Unsafe state")
        result = self.cad.call("query", target=target)
        self.log("query", result)
        independent = self.lab("status")
        m = independent["model"]
        require(independent["active"] == target["expectedPath"] == m["path"], "Wrong native drawing")
        require(set(independent["opened"].values()) == {x["path"] for x in state["documents"]}, "List mismatch")
        require(result["modelCount"] == m["count"] and a["dbmod"] == m["dbmod"], "Model count/DBMOD")
        require(m["currentLayer"] == state["summary"]["currentLayer"], "Current layer mismatch")
        require({r["handle"] for r in m["entities"]} == {r["handle"] for r in result["entities"]}, "Handles")
        if alias in "BC":
            x = {"B": 2000, "C": 3000}[alias]
            require(m["count"] == 1 and "M2_" + alias in state["summary"]["sample"], "Missing marker")
            ent = m["entities"][0]
            require(ent["layer"] == "M2_" + alias and ent["feature"] ==
                    {"start": [x, 0, 0], "end": [x, 500, 0]}, "Incorrect marker")
        if empty:
            require(m["count"] == 0, "Need empty drawing")
        print(alias, target["documentId"][:8], target["activationId"], a["dbmod"], m["count"], flush=True)
        return target, result["entities"]

    def command(self, action, alias, expected):
        self.lab(action, alias)
        deadline = time.monotonic() + 7
        while True:
            result = self.cad.call("documents")
            a = result["active"]
            if expected is None and a is None and not result["documents"]:
                self.log("empty", result)
                return
            if (expected and a and a["target"]["expectedPath"] == self.path(expected)
                    and a["cmdActive"] == 0 and a["quiescent"] and a["editorQuiescent"]):
                return
            require(time.monotonic() < deadline, f"Transition {action} to {expected} failed")
            time.sleep(0.15)

    def plan(self, target):
        require(target["expectedPath"] == self.path("A"), "Only A can be edited")
        state = self.cad.current(self.path("A"))
        require(state["active"]["writeEnabled"] and state["active"]["target"] == target, "Lease changed")
        fields = dict(target=target, coordinates={"frame": "WCS", "unit": "mm", "angleUnit": "deg"},
                      operations=[dict(id="marker", op="line", start=[100, 100, 0], end=[100, 820, 0], layer="0")])
        v = self.cad.call("validate", **fields)
        require(v["modelCount"] == 0, "A is not blank")
        request = make_request("apply", **fields, validationId=v["validationId"])
        self.log("prepared", request)
        return request

    def reject(self, request, codes):
        # Send the pinned request unchanged from a separate connection. Exercise server-side checks.
        with Client.connect(pid=self.pid, session_id=self.session) as other:
            r = other.send(request)
        self.log("negative", r)
        require(not r["ok"] and r["code"] in codes and r["committed"] is False and not r["saved"],
                f"Unexpected result: {r}")
        print("refused", r["code"], flush=True)

    def across(self):
        a, _ = self.expect("A", empty=True)
        request = self.plan(a)
        self.command("open", "B", "B")
        b, before = self.expect("B")
        require(b["documentId"] != a["documentId"], "Document identity collision")
        self.reject(request, {"WRONG_DOCUMENT"})
        require(self.expect("B")[1] == before, "B changed!")
        self.command("activate", "A", "A")
        self.expect("A", empty=True)

    def return_to_a(self):
        a, _ = self.expect("A", empty=True)
        request = self.plan(a)
        self.command("activate", "B", "B")
        self.expect("B")
        self.command("activate", "A", "A")
        back, _ = self.expect("A", empty=True)
        require(a["documentId"] == back["documentId"] and a["activationId"] != back["activationId"],
                "Activation must rotate independently of documentId")
        self.reject(request, {"STALE_ACTIVATION"})
        self.expect("A", empty=True)

    def reopen(self):
        a, _ = self.expect("A", empty=True)
        request = self.plan(a)
        self.command("close", "A", "B")
        self.expect("B")
        self.command("open", "A", "A")
        new, _ = self.expect("A", empty=True)
        require(new["documentId"] != a["documentId"], "Reopen reused identity")
        self.reject(request, {"WRONG_DOCUMENT"})
        self.expect("A", empty=True)

    def zero(self):
        self.expect("A", empty=True)
        self.command("close", "A", "B")
        self.expect("B")
        self.command("close", "B", None)
        self.cad.reconnect()
        empty = self.cad.call("status")
        self.log("empty-verified", empty)
        require(empty["active"] is None and not empty["documents"], "Unexpected active document")
        require(self.lab("status")["active"] is None, "Unexpected native drawing")
        self.command("open", "C", "C")
        self.expect("C")
        self.command("open", "A", "A")
        self.expect("A", empty=True)
        self.command("open", "B", "B")
        self.expect("B")
        self.command("activate", "A", "A")
        self.expect("A", empty=True)

    def write_undo(self):
        a, _ = self.expect("A", empty=True)
        initial = self.cad.current(self.path("A"))["active"]["revision"]
        request = self.plan(a)
        original = self.cad.send(request)
        self.log("write", original)
        require(original["ok"] and original["committed"] and not original["saved"], f"Write failed {original}")
        state = self.cad.current(self.path("A"))
        self.log("dirty", state)
        require(state["active"]["revision"] > initial, "Missing native object event for create")
        require(state["active"]["dbmod"] & 1 and state["undoableRequestId"] == request["requestId"], "Dirty bit or U")
        require(self.cad.send(request) == {**original, "replayed": True}, "Replay diverged")
        _, model = self.expect("A")
        require(len(model) == 1 and model[0]["end"] == [100, 820, 0], "Incorrect readback after replay")
        command = make_request("undo", target=a, referenceId=request["requestId"])
        undo = self.cad.send(command)
        self.log("undo", undo)
        require(undo["ok"] and undo["data"]["verified"] and undo["data"]["modelCount"] == 0, f"Undo failed {undo}")
        require(self.cad.send(command) == {**undo, "replayed": True}, "Duplicate undo was not idempotent")
        self.expect("A", empty=True)
        require(self.cad.current(self.path("A"))["active"]["revision"] > state["active"]["revision"],
                "Missing native object event for undo")

    def disconnect(self):
        a, _ = self.expect("A", empty=True)
        request = self.plan(a)
        ref = request["requestId"]
        # The direct client receives but does not acknowledge the response before disconnecting.
        channel = Pipe(self.cad.endpoint)
        try:
            r = json.loads(channel.exchange(json.dumps(request).encode(), 12))
        finally:
            channel.close()
        r.pop("receipt", None)
        self.log("without-ack", r)
        require(r["committed"] and not r["saved"] and r["ok"], "Commit was not confirmed")
        state = self.cad.call("status")
        self.log("before-ack", state)
        require(state["active"]["dbmod"] & 1, "Drawing did not get DBMOD database bit")
        require(state["pendingWriteId"] == ref and not state["active"]["writeEnabled"], "Pending receipt")
        _, original = self.expect("A")
        require(len(original) == 1 and original[0]["end"] == [100, 820, 0], "A marker")
        self.command("activate", "B", "B")
        self.expect("B")
        self.cad.reconnect()
        h = self.cad.request_status(ref)
        self.log("receipt-after-switch", h)
        require(h["historical"] and h["phase"] == "done" and h["result"] == r, "Wrong historical receipt")
        pending = self.cad.call("status")
        self.log("pending-in-b", pending)
        require(pending["pendingWriteId"] == ref and not pending["active"]["writeEnabled"], "Query unlocked B")
        denied = make_request("undo", target=a, referenceId=ref)
        self.reject(denied, {"RECEIPT_PENDING"})
        self.expect("B")
        self.command("activate", "A", "A")
        back, current = self.expect("A")
        require(current == original, "A changed across switch")
        require(back["documentId"] == a["documentId"] and back["activationId"] != a["activationId"],
                "Require the original document on a new activation")

        def verify(result):
            require(result == r, "Wrong pending write")
            rows = self.cad.call("verify", target=back, handles=[original[0]["handle"]])
            native = self.lab("status")
            entity = native["model"]["entities"][0]
            require(rows["modelCount"] == 1 and rows["entities"] == original and
                    native["active"] == self.path("A") and native["model"]["count"] == 1 and
                    entity["handle"] == original[0]["handle"] and
                    entity["feature"] == {"start": [100, 100, 0], "end": [100, 820, 0]}, "A marker mismatch")

        self.log("reconciled-in-a", self.cad.reconcile(ref, verify=verify))
        require(self.cad.call("status")["pendingWriteId"] is None, "A receipt not acknowledged")
        self.reject(denied, {"RECEIPT_PENDING"})
        self.command("activate", "B", "B")
        self.expect("B")
        self.reject(make_request("undo", target=a, referenceId=ref), {"WRONG_DOCUMENT"})
        self.expect("B")
        self.command("activate", "A", "A")
        back, _ = self.expect("A")
        self.reject(make_request("undo", target=back, referenceId=ref), {"STALE_UNDO"})
        require(self.expect("A")[1] == original, "Wrong undo")

    def lost_reply(self):
        """After disconnect(): abandon the connection before ever reading an apply reply."""
        import _winapi
        import struct
        from gcadai.transport import _wait

        a, baseline = self.expect("A")
        state = self.cad.current(self.path("A"))
        require(state["active"]["writeEnabled"] and len(baseline) == 1, "Need A marker")
        marker = baseline[0]
        require(marker["type"] == "line" and marker["layer"] == "0" and marker["start"] == [100, 100, 0]
                and marker["end"] == [100, 820, 0], "Wrong initial marker")
        fields = dict(target=a, coordinates={"frame": "WCS", "unit": "mm", "angleUnit": "deg"},
                      operations=[dict(id="edit", op="setLine", handle=marker["handle"], layer="0",
                                       expectedStart=marker["start"], expectedEnd=marker["end"],
                                       start=marker["start"], end=[100, 840, 0])])
        v = self.cad.call("validate", **fields)
        req = make_request("apply", validationId=v["validationId"], **fields)
        self.log("dispatch", req)
        ref = req["requestId"]
        body = json.dumps(req, ensure_ascii=False).encode("utf-8")
        frame = struct.pack("<I", len(body)) + body
        channel = Pipe(self.cad.endpoint)
        try:
            deadline = time.monotonic() + 4
            channel._open(deadline)
            sent = _wait(*_winapi.WriteFile(channel._handle, frame, overlapped=True), deadline)
            require(sent == len(frame), "Incomplete frame")
        finally:
            channel.close()
        self.log("disconnected", {"readBytes": 0, "sentBytes": sent})
        deadline = time.monotonic() + 12
        while True:
            response = self.cad.send(make_request("request_status", sessionId=self.session, referenceId=ref))
            if response["ok"] and response["data"]["phase"] == "done":
                break
            require(time.monotonic() < deadline, "Unknown outcome, do not resend")
            time.sleep(0.05)
        self.log("query-original", response)
        require(response["data"]["result"]["committed"] is True, "Unknown commit")
        s = self.cad.current(self.path("A"))
        require(s["pendingWriteId"] == ref and not s["active"]["writeEnabled"], "Pending commit was unlocked")
        changed = [{**marker, "end": [100, 840, 0]}]

        def verify(result):
            require(result["requestId"] == ref and result["documentId"] == a["documentId"], "Wrong commit")
            require(self.cad.call("query", target=a)["entities"] == changed, "Geometry mismatch")
            m = self.lab("status")["model"]
            require(m["path"] == self.path("A") and m["count"] == 1 and m["dbmod"] & 1
                    and m["entities"][0]["feature"]["end"] == [100, 840, 0], "Independent mismatch")

        self.log("confirmed", self.cad.reconcile(ref, verify=verify))
        require(self.cad.current(self.path("A"))["undoableRequestId"] == ref, "Wrong U")
        self.log("reverted", self.cad.call("undo", target=a, referenceId=ref))
        require(self.expect("A")[1] == baseline, "Unexpected model after U")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", required=True, type=int)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=["across", "return_to_a", "reopen", "zero", "write_undo", "disconnect",
                                     "lost_reply"])
    args = ap.parse_args()
    require(re.fullmatch(r"[\w-]{1,64}", args.run, flags=re.ASCII), "Bad fixture name")
    evidence = ROOT / "reports" / "runs" / f"mdi-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(evidence, flush=True)
    with evidence.open("x", encoding="utf-8") as out:
        case = Case(args.run, args.pid, args.session, out)
        with case.cad:
            getattr(case, args.case)()
            case.log("pass", args.case)
    print("PASS", args.case)


if __name__ == "__main__":
    main()
