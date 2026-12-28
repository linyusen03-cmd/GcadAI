"""Controlled D05 repair of the sole Lab dimension. Requires a fresh, empty A."""
import argparse
from hashlib import sha256
from math import dist
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from dimension_probe import DimensionCase, ROOT, Operations, require
from gcadai import GcadError, make_request

METHOD = "reassociate_dimension"


def exercise(probe, undo):
    cad = probe.cad
    path = probe.path("A")
    cap = cad.call("capabilities")
    require(cap["controlledWrite"] and METHOD in cap["approvalMethods"], "Need controlled D05")
    initial = probe.check_target()
    target = initial["target"]
    baseline = probe.lab("status")
    require(initial["dbmod"] == baseline["model"]["count"] == baseline["model"]["dbmod"] == 0
            and baseline["opened"] == {"A": path} and baseline["active"] == path, "Need fresh empty A")
    digest = sha256(Path(path).read_bytes()).hexdigest()

    def step(stage, action):
        probe.check_target()
        response = probe.lab("dimprobe" + action, "A")
        require(response["requested"] == stage, "Unexpected Lab step")
        deadline = time.monotonic() + 10
        while True:
            result = probe.lab("dimprobestatus", "A")
            if not result["running"]:
                break
            require(time.monotonic() < deadline, "Unknown outcome, inspect the original request")
            time.sleep(.15)
        require(result["error"] is None and result["stage"] == stage, str(result))
        return result

    def audit():
        return probe.lab("dimprobeaudit", "A")

    def read():
        rows = Operations(cad, path).read("query_entities")["result"]["entities"]
        probe.log("independent", rows)
        require(len(rows) == 3 and set(handles) == {row["handle"] for row in rows}, "Object identity changed")
        return {row["handle"]: row for row in rows}

    step(1, "create")
    step(2, "bind")
    wrong = step(3, "near")
    handles = wrong["handles"]
    wanted, old, dim = handles
    original = audit()
    before = read()

    def ref(handle):
        return {"handle": handle, "etag": before[handle]["etag"]}

    args = {"dimension": ref(dim), "original": ref(old), "target_line": ref(wanted)}
    for bad in [dict(args, dimension=dict(ref(dim), etag="0" * 64)),
                dict(args, original=ref(wanted), target_line=ref(old))]:
        try:
            Operations(cad, path).validate(METHOD, bad)
        except GcadError as exc:
            probe.log("rejection", exc.response)
            require(exc.response["code"] in ("STALE_ENTITY", "DIM_GEOMETRY", "PROTECTED_ASSOCIATION")
                    and exc.response["committed"] is False, str(exc))
        else:
            raise RuntimeError("Unexpected permission for a stale or swapped repair")
    ops = Operations(cad, path)
    plan = ops.validate(METHOD, args)
    preview = plan["preview"]
    probe.log("plan", plan)
    require(plan["approvalRequired"] and preview["dry_run"] and not preview["committed"]
            and preview["affected_count"] == 1 and preview["original"] == before[old]
            and preview["dimension"] == before[dim] and preview["target_line"] == before[wanted]
            and read() == before and audit() == original, "Preview mismatch or modified source")
    grant = dict(decision="approve_once", expectedPath=path, method=METHOD,
                 validationId=plan["validationId"], previewDigest=plan["previewDigest"])
    request = uuid4().hex
    probe.log("pending", {"requestId": request, "args": args, "approval": grant})

    def verify(reply):
        probe.log("verification", reply)
        require(reply["committed"] and not reply["saved"] and reply["data"]["verified"], "Commit unverified")
        rows = read()
        require(rows[old] == before[old] and rows[wanted] == before[wanted]
                and dist(rows[dim]["start"], rows[wanted]["start"]) < 1e-7
                and dist(rows[dim]["end"], rows[wanted]["end"]) < 1e-7
                and abs(rows[dim]["measurement"] - rows[wanted]["length"]) < 1e-7,
                "Wrong geometry or modified lines")
        after = audit()
        selected, neighbor, dimension = after["rows"]
        link = dimension["dictionary"]["ACAD_DIMASSOC"]
        require(selected["reactors"] == [link] and neighbor["reactors"] == [] and
                dimension["reactors"] == [link], "Persistent association mismatch")

    reply = ops.apply(plan["validationId"], request_id=request, approval=grant, verify=verify)
    probe.log("applied", reply)
    require(reply["ok"] and reply["requestId"] == request, "Unconfirmed repair")
    if undo:
        require(cad.current(path)["undoableRequestId"] == request, "One-step undo unavailable")
        operation = make_request("undo", target=target, referenceId=request)
        probe.log("undo-request", operation)
        reply = cad.send(operation)
        probe.log("undone", reply)
        require(reply["ok"] and reply["data"]["verified"] and read() == before
                and audit()["rows"] == original["rows"], "Undo did not restore the original binding")
    else:
        probe.lab("dimproberepaired", "A")
        for stage, action, scale in [(7, "near", 100), (8, "start", 110), (9, "end", 130)]:
            step(stage, action)
            rows = read()
            require(abs(rows[dim]["measurement"] - scale * wrong["unit"]) < 1e-7
                    and dist(rows[dim]["start"], rows[wanted]["start"]) < 1e-7
                    and dist(rows[dim]["end"], rows[wanted]["end"]) < 1e-7, "Endpoint did not follow")
    require(sha256(Path(path).read_bytes()).hexdigest() == digest, "Disk changed")
    probe.log("pass", {"undo": undo, "requestId": request, "handles": handles, "sha256": digest})
    print("PASS", request, "undo" if undo else "follow")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--undo", action="store_true")
    args = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Invalid run")
    report = ROOT / "reports/runs" / f"dimrepair-{args.run}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf-8") as output:
        test = DimensionCase(args, output)
        with test.cad:
            try:
                exercise(test, args.undo)
            except Exception as error:
                test.log("stop", getattr(error, "response", str(error)))
                raise
