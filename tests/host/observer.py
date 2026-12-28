"""Independent native command sequence for change tracking. Never reissue a missing reply."""
import argparse
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import ROOT, Case, require
from gcadai import make_request
from gcadai.operations import Operations


def exercise(test, *, erase=False):
    t, _ = test.expect("A", empty=True)
    path = test.path("A")
    cad = test.cad
    initial = cad.current(path)
    require(initial["active"]["dbmod"] == 0 and initial["active"]["writeEnabled"] and
            len(initial["documents"]) == 1, "Only the sole, clean A is eligible")
    sub = cad.call("subscribe", target=t)
    test.log("subscription", sub)
    cursor = sub["sequence"]
    handles = []
    before = []
    mismatches = []
    stages = [("externaladd", "manual"), ("externaledit", "manual"),
              ("externalundo", "undo"), ("externalredo", "redo")]
    if erase:
        require((test.base / "lab/erase.local").is_file(), "Separate deletion grant required")
        stages.extend([("externalerase", "manual"), ("externalrestore", "undo"), ("externalreerase", "redo")])
    for stage, (action, origin) in enumerate(stages, 1):
        prior = cad.current(path)["active"]
        require(prior["target"] == t and prior["cmdActive"] == 0 and prior["writeEnabled"], "Changed target")
        response = test.lab(action, "A")
        require(response["requested"] == stage, "Lab stage mismatch")
        deadline = time.monotonic() + 15
        while True:
            observed = test.lab("externalstatus", "A")
            require(not observed["error"] and not observed["failed"], str(observed))
            if not observed["running"]:
                break
            require(time.monotonic() < deadline, "Lab outcome unresolved")
            time.sleep(.15)
        require(observed["stage"] == stage, "Check staged command")
        if stage == 1:
            handles = observed["handles"]
        now = cad.current(path)["active"]
        require(now["target"] == t and now["revision"] > prior["revision"] and now["dbmod"] & 1,
                "Missing notification or wrong drawing")
        ops = Operations(cad, path)
        rows = ops.read("query_entities")["result"]["entities"]
        test.log("full", {"state": now, "rows": rows})
        if stage >= 5:
            require(observed["handles"] == handles and rows == (before[1] if stage == 6 else before[1][:1]),
                    "External removal, undo or redo did not preserve handles and data")
            delta = cad.call("changes", target=t, since=cursor)
            test.log("delta", delta)
            cursor = delta["sequence"]
            expected = "added" if stage == 6 else "deleted"
            events = delta["changes"]
            print(action, now["revision"], cursor, events, flush=True)
            if not (not delta["requiresReread"] and len(events) == 1 and events[0]["source"] == origin
                    and not events[0]["requestId"] and len(events[0]["objects"]) == 1
                    and events[0]["objects"][0]["handle"] == handles[1]
                    and events[0]["objects"][0]["kind"] == expected):
                mismatches.append((action, delta["reason"]))
            continue
        require([r["handle"] for r in rows] == handles == observed["handles"], "Replaced entity")
        line, text = rows
        y = 180 if stage in (2, 4) else 100
        label = "M2-B" if stage in (2, 4) else "M2-A"
        require(line["start"] == [100, y, 0] and line["end"] == [900, y, 0] and text["text"] == label
                and text["position"] == [100, 220, 0], "Readback mismatch")
        if stage in (1, 2):
            before.append(rows)
        else:
            require(rows == before[stage-3], "Undo or redo diverged")
        delta = cad.call("changes", target=t, since=cursor)
        test.log("delta", delta)
        cursor = delta["sequence"]
        print(action, now["revision"], cursor, delta["reason"],
              [(x["source"], x["objects"]) for x in delta["changes"]], flush=True)
        expected = "added" if stage == 1 else "modified"
        changes = delta["changes"]
        if not (not delta["requiresReread"] and len(changes) == 1 and changes[0]["source"] == origin
                and not changes[0]["requestId"] and len(changes[0]["objects"]) == 2
                and {(r["handle"], r["kind"]) for r in changes[0]["objects"]} == {(h, expected) for h in handles}):
            mismatches.append((action, delta["reason"]))
        if stage == 1:
            # Freeze exactly one potential label update. This plan must never overwrite a later edit.
            args = {"document_id": t["documentId"], "space": "Model", "if_revision": now["revision"],
                    "expected_insunits": 4, "updates": [dict(handle=text["handle"], etag=text["etag"],
                                                             set={"text": "M2-STALE"})]}
            fields = dict(method="update_entities_batch", target=t, args=args,
                          coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"))
            preview = cad.call("validate", **fields)
            stale = make_request("apply", validationId=preview["validationId"], **fields)
            test.log("frozen", stale)
        if stage == 2:
            test.reject(stale, {"STALE_PLAN", "STALE_READ"})
            require(ops.read("query_entities")["result"]["entities"] == rows, "Stale plan changed drawing")
    if erase:
        test.command("open", "B", "B")
        test.expect("B")
        test.command("activate", "A", "A")
        active = cad.rebind_current(path)["active"]
        require(active["target"]["documentId"] == t["documentId"] and
                active["target"]["activationId"] != t["activationId"], "Reactivation not detected")
        test.reject(make_request("changes", target=t, since=cursor), {"STALE_ACTIVATION", "WRONG_DOCUMENT"})
        require(Operations(cad, path).read("query_entities")["result"]["entities"] == before[1][:1], "Switch drift")
        test.log("reactivated", active)
    test.log("completed", {"mismatches": mismatches, "handles": handles})
    require(not mismatches, f"Review change source and re-read reasons: {mismatches}")
    test.log("pass", "external")
    print("PASS external")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    opts = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", opts.run), "Invalid run")
    log = ROOT / "reports/runs" / f"observer-{opts.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as output:
        test = Case(opts.run, opts.pid, opts.session, output)
        with test.cad:
            exercise(test)
