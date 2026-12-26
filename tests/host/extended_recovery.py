"""Abandon one extended edit before reading the response. Requires the completed observer fixture."""
import _winapi
import argparse
import json
from pathlib import Path
import re
import struct
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import Case, ROOT, Pipe, require, make_request
from gcadai import GcadError
from gcadai.operations import Operations
from gcadai.transport import _wait


def run(test):
    cad, path = test.cad, test.path("A")
    s = cad.current(path)
    a = s["active"]
    t = a["target"]
    require(a["writeEnabled"] and a["cmdActive"] == 0 and a["documentCount"] == 1 and not a["isReadOnly"]
            and a["unit"] == "mm" and a["dbmod"] == 1 and test.lab("externalstatus", "A")["stage"] == 4,
            "Requires sole A after the independent editor exercise")
    check = Operations(cad, path)
    rows = check.read("query_entities")["result"]["entities"]
    line, label = rows
    require(line["type"] == "Line" and line["start"] == [100, 180, 0] and line["end"] == [900, 180, 0]
            and label["type"] == "Text" and label["text"] == "M2-B", "Observer baseline")
    test.log("initial", rows)
    fields = dict(method="update_entities_batch", target=t,
                  coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                  args={"document_id": t["documentId"], "if_revision": a["revision"], "space": "Model",
                        "expected_insunits": 4, "updates": [{"handle": line["handle"], "etag": line["etag"],
                                                           "set": {"end": [940, 180, 0]}}]})
    plan = cad.call("validate", **fields)
    require(plan["preview"]["affected_count"] == 1 and
            check.read("query_entities")["result"]["entities"] == rows, "Unexpected plan")
    req = make_request("apply", validationId=plan["validationId"], **fields)
    ref = req["requestId"]
    test.log("dispatch", req)
    payload = json.dumps(req, ensure_ascii=False).encode()
    frame = struct.pack("<I", len(payload)) + payload
    channel = Pipe(cad.endpoint)
    try:
        deadline = time.monotonic() + 5
        channel._open(deadline)
        sent = _wait(*_winapi.WriteFile(channel._handle, frame, overlapped=True), deadline)
        require(sent == len(frame), "Incomplete request. Do not retransmit.")
    finally:
        channel.close()
    test.log("disconnected", {"requestId": ref, "sentBytes": sent, "readBytes": 0})
    deadline = time.monotonic() + 20
    while True:
        history = cad.send(make_request("request_status", sessionId=test.session, referenceId=ref))
        if history["ok"] and history["data"]["phase"] == "done":
            break
        require(time.monotonic() < deadline, "Unknown outcome. Do not reissue the edit.")
        time.sleep(.05)
    result = history["data"]["result"]
    test.log("history", history)
    require(result["committed"] and result["ok"] and result["data"]["verified"] and not result["saved"]
            and result["requestId"] == ref and result["documentId"] == t["documentId"], "Unknown outcome")
    require(cad.current(path)["pendingWriteId"] == ref, "Lost acknowledgment must hold the write lock")
    test.command("open", "B", "B")
    b, before = test.expect("B")
    cad.reconnect()
    again = cad.request_status(ref)
    test.log("history-in-b", again)
    require(again["historical"] and again["result"] == result, "History does not match original")
    try:
        cad.reconcile(ref, verify=lambda _: require(False, "Unexpected confirmation in B"))
    except GcadError as err:
        test.log("reconcile-in-b", err.response)
        require(err.response["code"] == "UNVERIFIED_DOCUMENT", "Wrong rejection code")
    else:
        raise RuntimeError("B acknowledged A")
    require(cad.call("status")["pendingWriteId"] == ref, "B unlocked A")
    test.reject(make_request("undo", referenceId=ref, target=b), {"RECEIPT_PENDING"})
    require(test.expect("B")[1] == before, "B changed")
    test.command("activate", "A", "A")
    active = cad.rebind_current(path)["active"]["target"]
    require(active["documentId"] == t["documentId"] and active["activationId"] != t["activationId"], "Wrong A")

    def verify(answer):
        require(answer == result, "Wrong receipt")
        after = Operations(cad, path).read("query_entities")["result"]["entities"]
        test.log("readback", after)
        actual, untouched = after
        require(untouched == label and actual["handle"] == line["handle"] and actual["layer"] == line["layer"]
                and actual["start"] == line["start"] and actual["end"] == [940, 180, 0] and
                actual["length"] == 840 and actual["etag"] != line["etag"], "Model mismatch")
        native = test.lab("status")["model"]
        require(native["count"] == 2 and native["entities"][0]["feature"] ==
                {"start": [100, 180, 0], "end": [940, 180, 0]}, "Independent check failed")

    test.log("confirmed", cad.reconcile(ref, verify=verify))
    s = cad.current(path)
    require(not s["pendingWriteId"] and s["active"]["writeEnabled"] and not s["undoableRequestId"],
            "Old undo survived switch")
    test.reject(make_request("undo", referenceId=ref, target=t), {"STALE_ACTIVATION"})
    test.reject({**req, "validationId": uuid4().hex}, {"ID_CONFLICT"})
    verify(result)
    test.log("pass", {"original": ref, "restoredWriteAccess": True})
    print("PASS extended_recovery", ref)


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    opts = ap.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", opts.run), "Run name")
    log = ROOT / "reports/runs" / f"recovery-{opts.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf8") as out:
        test = Case(opts.run, opts.pid, opts.session, out)
        with test.cad:
            run(test)
