"""V1.2 I. Primary-channel triggers and recovery, one explicit phase per invocation."""
import _winapi
import importlib.util
import json
from pathlib import Path
import struct
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from trial_guard import ROOT, Trial, log, parser, require


def run(t, stream):
    args = t.args
    offline = args.case == "offline" and args.phase == "trigger"
    if args.case != "offline":
        t.require_registration()
    sys.path.insert(0, str(ROOT / "src/gcadai-python"))
    from gcadai import Client, endpoints, make_request
    from gcadai.transport import Pipe, _wait

    class Logged(Client):
        def send(self, request, **kwargs):
            # Never retain the acknowledgement credential.
            result = super().send(request, **kwargs)
            log(stream, "exchange", {k: result.get(k) for k in (
                "channel", "sessionId", "processId", "documentId", "requestId", "action", "ok", "code",
                "committed", "saved")})
            return result

    log(stream, "identity", dict(t.identity, channel="dotnet", phase=args.phase, isolated=True, noSite=True))
    initial = [] if args.alias == "A" else [dict(handle="2A8", layer="M2_B", start=[2000, 0, 0], end=[2000, 500, 0])]
    if args.phase == "trigger":
        require(not t.marker("triggered").exists() and not t.marker("issued").exists(),
                "Already triggered or outcome unknown. Inspect the recorded request; never reissue.")
    else:
        require(not t.marker("recovered").exists(), "Recovery already completed")
        trigger = t.load("triggered", new_offline_process=True)
        standby = t.load("inspected", new_offline_process=True)
        observed = standby["observed"]
        require(standby["channel"] == "COM" and not standby["committed"] and not standby["saved"]
                and standby["pid"] == trigger["pid"] and standby["start"] == trigger["start"]
                and standby.get("original") == trigger.get("referenceId") and trigger["rows"] == observed["rows"]
                and trigger["dbmod"] == observed["dbmod"], "Standby evidence does not match trigger")
    if offline:
        require(not any(item.pid == args.pid for item in endpoints()), "Loaded v2 endpoint, not offline")
        reason = "NO_V2_ENDPOINT"
        t.save("triggered", reason=reason, rows=initial, dbmod=0, committed=False, saved=False)
        log(stream, "offline", dict(reason=reason, noFallback=True, committed=False, saved=False))
        return

    def history(client, ref):
        deadline = time.monotonic() + 15
        while True:
            item = client.send(make_request("request_status", sessionId=args.session, referenceId=ref))
            if item["ok"] and item["data"]["phase"] == "done":
                break
            require((item["ok"] or item.get("code") == "UNKNOWN_REQUEST") and time.monotonic() < deadline,
                    "Original request outcome unknown. Stop, never retransmit.")
            time.sleep(.08)
        original = item["data"]["result"]
        require(item["data"]["historical"] and original["requestId"] == ref and original["ok"]
                and original["action"] == "apply" and original["data"]["verified"] and original["committed"]
                and not original["saved"] and original["expectedPath"] == str(t.path)
                and original["sessionId"] == args.session and original["processId"] == args.pid,
                "Unverified original outcome")
        result = {k: original[k] for k in ("requestId", "documentId", "activationId", "committed", "saved")}
        result["handles"] = original["data"]["receipt"]["handles"]
        log(stream, "confirmed_history", result)
        return result

    require(args.session, "Use the exact v2 session")
    with Logged.connect(pid=args.pid, session_id=args.session, timeout=30) as client:
        caps = client.call("capabilities")
        require(caps["controlledWrite"] and not caps["inspectionOnly"] and not caps["autoSave"]
                and not caps["sandboxOnly"] and not caps["testPaths"], "Wrong plugin edition")
        log(stream, "capabilities", {"actions": caps["actions"], "methods": caps["methods"]})
        if args.case == "lost" and args.phase == "recover":
            require(trigger["sessionId"] == args.session, "Original session is no longer available")
            original = history(client, trigger["referenceId"])
            require(original == trigger["history"], "Original history changed")
        bound = client.rebind_current(t.path)
        target = bound["active"]["target"]

        def state():
            t.verify()
            current = client.current(t.path)
            active = current["active"]
            opened = {Path(d["path"]) for d in current["documents"]}
            require(active["target"] == target and target["space"] == "model" and not active["isReadOnly"]
                    and active["cmdActive"] == 0 and not active["command"] and not active["cmdNames"]
                    and active["quiescent"] and active["editorQuiescent"] and active["insunits"] == 4
                    and active["unit"] == "mm" and current["summary"]["currentLayer"] == "0"
                    and len(opened) == len(current["documents"]) and opened <= {t.path, t.other}
                    and t.path in opened and not current["blocked"] and not current["dispatchStalled"],
                    "Not the authorized idle model")
            return current

        def snapshot():
            s = state()
            page = client.call("query", target=target)
            rows = [{k: row[k] for k in ("handle", "layer", "start", "end")} for row in page["entities"]]
            require(page["modelCount"] == len(rows) <= 1 and all(r["type"] == "line" for r in page["entities"])
                    and page["revision"] == s["active"]["revision"]
                    and state()["active"] == s["active"], "Unexpected model or unstable read")
            log(stream, "readback", dict(target=target, dbmod=s["active"]["dbmod"], rows=rows,
                                        layerCount=s["summary"]["layerCount"], pending=s["pendingWriteId"]))
            return s, rows

        s, rows = snapshot()
        a = s["active"]
        if args.phase == "recover":
            require(rows == observed["rows"] and a["dbmod"] == observed["dbmod"]
                    and s["summary"]["layerCount"] == observed["layerCount"]
                    and s["summary"]["currentLayer"] == observed["currentLayer"],
                    "Current drawing differs from standby")
            if args.case != "offline":
                require(trigger["target"] == target, "Trial activation or document identity changed")
            if args.case == "lost":
                ref = trigger["referenceId"]
                require(s["pendingWriteId"] == ref and not a["writeEnabled"], "Original receipt is not pinned")

                def verify(old):
                    require(old["requestId"] == ref and old["documentId"] == target["documentId"]
                            and old["data"]["receipt"]["handles"] == [rows[0]["handle"]]
                            and snapshot()[1] == rows, "Mismatched commit or geometry")

                confirmed = client.reconcile(ref, verify=verify)
                require(confirmed["ok"] and confirmed["requestId"] == ref, "Original receipt not reconciled")
                log(stream, "reconciled", dict(referenceId=ref, saved=False, committed=True))
            current = state()
            require(current["pendingWriteId"] is None and current["active"]["writeEnabled"], "Recovery incomplete")
            new_id = uuid4().hex
            require(new_id != trigger.get("referenceId"), "Expected a fresh id")
            new = client.send(make_request("read", request_id=new_id, target=target, method="query_entities",
                args=dict(document_id=target["documentId"], space="Model", if_revision=current["active"]["revision"])))
            page = new["data"]["result"] if new["ok"] else {}
            require(new["ok"] and new["channel"] == "dotnet" and new["requestId"] == new_id and not new["committed"]
                    and not new["saved"] and not new.get("replayed") and page["next_offset"] is None
                    and [{k: r[k] for k in ("handle", "layer", "start", "end")} for r in page["entities"]] == rows
                    and state()["active"] == current["active"], "Fresh request failed or changed the model")
            t.save("recovered", channel="dotnet", original=trigger.get("referenceId"), fresh=new_id, target=target,
                   rows=rows, pending=None, saved=False, committed=False)
            log(stream, "pass", dict(target=target, requestId=new_id, original=trigger.get("referenceId"), rows=rows))
            return

        require(rows == initial and a["dbmod"] == 0 and a["writeEnabled"] and s["pendingWriteId"] is None,
                "Expected a clean registered fixture")
        if args.case == "missing":
            unsupported = "unavailable_fixture_reader"
            require(unsupported not in caps["methods"], "Use a genuinely absent reader")
            failed = client.send(make_request("read", target=target, method=unsupported,
                args=dict(document_id=target["documentId"], space="Model", if_revision=a["revision"])))
            require(not failed["ok"] and failed["code"] in ("BAD_METHOD", "UNSUPPORTED")
                    and failed["committed"] is False and failed["saved"] is False
                    and snapshot() == (s, rows), "Missing capability was not fail-closed")
            t.save("triggered", reason=failed["code"], sessionId=args.session, target=target, rows=rows, dbmod=0,
                   referenceId=failed["requestId"], method=unsupported, committed=False, saved=False)
            log(stream, "missing", dict(method=unsupported, code=failed["code"], requestId=failed["requestId"]))
            return

        require(args.case == "lost" and args.alias == "A" and not rows and a["documentCount"] == 1, "Only empty A")
        fields = dict(target=target, method="create_entities_batch", coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                      args=dict(document_id=target["documentId"], space="Model", expected_insunits=4,
                                if_revision=a["revision"], entities=[dict(type="Line", layer="0",
                                start=[100, 40, 0], end=[420, 40, 0])]))
        plan = client.call("validate", **fields)
        require(plan["preview"]["dry_run"] and plan["preview"]["affected_count"] == 1
                and snapshot()[1] == [] and state()["active"] == a, "Validation changed A")
        request = make_request("apply", validationId=plan["validationId"], **fields)
        ref = request["requestId"]
        body = json.dumps(request, ensure_ascii=False, allow_nan=False).encode("utf8")
        frame = struct.pack("<I", len(body)) + body
        # Reserve the one-shot record before entering the write path. A failed transmission
        # leaves this record in place and can never be retried by the trigger script.
        t.save("issued", requestId=ref, sessionId=args.session, target=target, validationId=plan["validationId"])
        log(stream, "dispatch_once", request)
        pipe = Pipe(client.endpoint)
        try:
            deadline = time.monotonic() + 8
            pipe._open(deadline)
            sent = _wait(*_winapi.WriteFile(pipe._handle, frame, overlapped=True), deadline)
            require(sent == len(frame), "Transmission incomplete. Do not retransmit.")
            original = history(client, ref)
        finally:
            pipe.close()
        log(stream, "closed_after_commit", dict(referenceId=ref, sentBytes=sent, responseBytesRead=0))
        require(history(client, ref) == original and original["documentId"] == target["documentId"]
                and original["activationId"] == target["activationId"] and len(original["handles"]) == 1,
                "Unstable history")
        held, actual = snapshot()
        require(actual == [dict(handle=original["handles"][0], layer="0", start=[100, 40, 0], end=[420, 40, 0])]
                and held["pendingWriteId"] == ref and not held["active"]["writeEnabled"]
                and held["active"]["dbmod"] & 1, "Receipt not held or write mismatch")
        t.save("triggered", reason="RESPONSE_NOT_READ", sessionId=args.session, target=target,
               referenceId=ref, history=original, rows=actual, dbmod=held["active"]["dbmod"], committed=True, saved=False)
        log(stream, "held", dict(referenceId=ref, automaticRetry=False, pending=True, noFallback=True))


if __name__ == "__main__":
    ap = parser()
    ap.add_argument("--phase", choices=("trigger", "recover"), required=True)
    ap.add_argument("--session")
    options = ap.parse_args()
    require(sys.flags.isolated and sys.flags.no_site and sys.dont_write_bytecode
            and importlib.util.find_spec("win32com") is None, "Use an isolated -I -S -B interpreter")
    trial = Trial(options)
    with trial.journal(options.phase) as evidence:
        run(trial, evidence)
    print("PASS", options.phase, options.case)
