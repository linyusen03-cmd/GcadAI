"""D05. A has four objects. Test U or save a new G, open it and move only its two lines."""
import argparse
from hashlib import sha256
import json
from math import dist
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from dimension_probe import DimensionCase, ROOT, Operations, require
from gcadai import make_request

METHOD = "reassociate_dimension"
BLANK = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"


def digest(path):
    require(path.resolve(strict=True) == path and path.is_file() and path.stat().st_nlink == 1, "Unexpected file")
    return sha256(path.read_bytes()).hexdigest().upper()


def exercise(probe, mode):
    cad = probe.cad
    a, g = (Path(probe.path(k)) for k in "AG")
    sidecar = g.with_suffix(".dwg.sha256")
    cfg = json.loads((probe.base / "lab/ready.json").read_text(encoding="utf-8"))
    for leaf, suffix in [("export.local", "G"), ("dim-more.local", "D05")]:
        marker = probe.base / "lab" / leaf
        digest(marker)
        require(marker.read_text(encoding="ascii") == f"{cfg['pid']}:{cfg['startTicks']}:{suffix}", "Wrong grant")
    require(g.parent.resolve(strict=True) == g.parent and all(not p.exists() and not p.is_symlink()
            for p in (g, sidecar)) and digest(a) == BLANK, "Need new G and the blank A")
    cap = cad.call("capabilities")
    require(cap["controlledWrite"] and {METHOD, "save_as"} <= set(cap["approvalMethods"]), "Controlled v2 required")
    initial = probe.check_target()
    initial_lab = probe.lab("status")
    require(initial["dbmod"] == initial_lab["model"]["dbmod"] == initial_lab["model"]["count"] == 0
            and initial_lab["opened"] == {"A": str(a)}, "Need sole clean A")

    for stage, action in enumerate(("create", "bind", "near"), 1):
        probe.check_target()
        requested = probe.lab("dimprobe" + action, "A")
        require(requested["requested"] == stage, "Unexpected preparation stage")
        deadline = time.monotonic() + 10
        while True:
            state = probe.lab("dimprobestatus", "A")
            if not state["running"]:
                break
            require(time.monotonic() < deadline, "Lab still running. Inspect original request")
            time.sleep(.15)
        require(state["stage"] == stage and state["error"] is None, str(state))

    unit = state["unit"]
    target, original, dim = state["handles"]
    prepared = probe.lab("dimcontrol", "A")
    handles = [r["Handle"] for r in prepared["rows"]]
    require(handles[:3] == state["handles"] and len(set(handles)) == 4, "Unexpected control set")
    control = handles[3]
    untouched = prepared["rows"][3]

    def read(path):
        page = Operations(cad, path).read("query_entities")["result"]
        rows = {r["handle"]: r for r in page["entities"]}
        probe.log("query", {"path": str(path), "rows": rows})
        require(page["next_offset"] is None and len(page["entities"]) == 4 and set(rows) == set(handles),
                "Four known entities required")
        return rows

    def audit(snapshot, linked):
        rows = snapshot["rows"]
        require([r["Handle"] for r in rows] == handles and rows[3] == untouched
                and snapshot["control"] == prepared["control"], "Control dimension changed")
        code = rows[2]["Link"]
        require(code and rows[2]["Reactors"] == [code] and rows[0 if linked == target else 1]["Reactors"] == [code]
                and rows[1 if linked == target else 0]["Reactors"] == [] and rows[3]["Reactors"] == [],
                "Incorrect persistent association")

    def follow(rows, linked, factor):
        require(rows[control] == before[control] and dist(rows[dim]["start"], rows[linked]["start"]) < 1e-7
                and dist(rows[dim]["end"], rows[linked]["end"]) < 1e-7
                and abs(rows[dim]["measurement"] - factor * unit) < 1e-7, "Endpoints or control diverged")

    before = read(a)
    audit(prepared, original)
    follow(before, original, 105)
    require(before[control]["type"] == "AlignedDimension" and
            abs(before[control]["measurement"] - unit * 40) < 1e-7, "Missing control")

    def submit(method, args, current, verify):
        probe.check_target()
        op = Operations(cad, a)
        plan = op.validate(method, args)
        preview = plan["preview"]
        probe.log("plan", plan)
        require(plan["approvalRequired"] and preview["dry_run"] and not preview["committed"]
                and read(a) == current and digest(a) == BLANK, "Preview changed source")
        if method == METHOD:
            require(preview["affected_count"] == preview["non_target_count"] == 1
                    and preview["original"] == current[original] and preview["dimension"] == current[dim]
                    and preview["target_line"] == current[target], "Wrong scope")
            audit(probe.lab("dimcheck", "A"), original)
        else:
            require(method == "save_as" and preview["destination"] == str(g) and preview["affected_count"] == 4
                    and not preview["overwrites_source"] and not preview["changes_active_path"]
                    and not g.exists() and not sidecar.exists(), "G is not new")
            audit(probe.lab("dimcheck", "A"), target)
        approval = dict(decision="approve_once", expectedPath=str(a), method=method,
                        validationId=plan["validationId"], previewDigest=plan["previewDigest"])
        rid = uuid4().hex
        probe.log("pending", {"request": rid, "method": method, "args": args, "approval": approval})
        reply = op.apply(plan["validationId"], request_id=rid, approval=approval, verify=verify)
        probe.log("applied", reply)
        require(reply["ok"] and reply["requestId"] == rid and not reply.get("replayed"), str(reply))
        return reply

    def verify_repair(reply):
        require(reply["committed"] and not reply["saved"] and reply["data"]["verified"] and
                reply["data"]["receipt"]["detached_verified"], "No detached-state proof")
        rows = read(a)
        require(rows[target] == before[target] and rows[original] == before[original], "Lines changed")
        follow(rows, target, 100)
        audit(probe.lab("dimcheck", "A"), target)

    args = {k: dict(handle=h, etag=before[h]["etag"]) for k, h in
            (("dimension", dim), ("original", original), ("target_line", target))}
    repaired = submit(METHOD, args, before, verify_repair)
    after = read(a)
    bound = probe.lab("dimcheck", "A")
    if mode == "undo":
        rid = repaired["requestId"]
        require(cad.current(a)["undoableRequestId"] == rid, "One U unavailable")
        request = make_request("undo", target=initial["target"], referenceId=rid)
        probe.log("undo_request", request)

        def restored(reply):
            require(reply["data"]["verified"] and reply["data"]["undone"] and read(a) == before, "U mismatch")
            native = probe.lab("dimcheck", "A")
            audit(native, original)
            require(native["rows"] == prepared["rows"], "Original link or control not restored")

        answer = cad.send(request, verify=restored)
        probe.log("undo", answer)
        require(answer["ok"] and not g.exists() and digest(a) == BLANK, "Undo or disk mismatch")
        probe.log("pass", {"mode": mode, "control": control, "source_unchanged": True})
        return

    def saved(reply):
        r = reply["data"]["receipt"]
        require(reply["committed"] and reply["saved"] and reply["data"]["verified"] and r["disk_verified"]
                and not r["source_saved"] and r["destination"] == str(g) and r["sha256"] == digest(g)
                and r["affected_count"] == 4 and r["dbmod_before"] == r["dbmod_after"]
                and digest(a) == BLANK and read(a) == after, "New G or source mismatch")

    copy = submit("save_as", dict(destination=str(g), confirm_all_changes=True), after, saved)
    sha = copy["data"]["receipt"]["sha256"]
    with sidecar.open("xb") as out:
        out.write(sha.encode("ascii"))
    registered = probe.lab("dimregister", "G")
    require(registered["sha256"] == sha and registered["rows"] == bound["rows"], "Disk association mismatch")
    probe.lab("open", "G")
    deadline = time.monotonic() + 12
    while True:
        docs = cad.call("documents")
        active = docs.get("active")
        if active and active["target"]["expectedPath"] == str(g) and active["cmdActive"] == 0 and active["quiescent"]:
            break
        require(time.monotonic() < deadline, "G open state unknown. Do not reissue")
        time.sleep(.15)
    current = cad.rebind_current(g)
    require({row["path"] for row in current["documents"]} == {str(a), str(g)} and
            current["active"]["target"]["documentId"] != initial["target"]["documentId"]
            and current["active"]["dbmod"] == 0 and current["active"]["writeEnabled"], "Wrong G")
    opened = probe.lab("dimattach", "G")
    audit(opened, target)
    require(read(g) == after and opened["rows"] == bound["rows"], "Reopened G differs")
    for stage, (action, factor) in enumerate((("near", 100), ("start", 110), ("end", 130)), 1):
        require(cad.current(g)["active"]["writeEnabled"] and digest(g) == sha, "G changed")
        require(probe.lab("dimcopy" + action, "G")["requested"] == stage, "Wrong G step")
        deadline = time.monotonic() + 10
        while True:
            result = probe.lab("dimcheck", "G")
            if not result["running"]:
                break
            require(time.monotonic() < deadline, "G movement result unknown")
            time.sleep(.15)
        require(result["stage"] == stage and result["error"] is None, str(result))
        audit(result, target)
        rows = read(g)
        follow(rows, target, factor)
        if stage == 1:
            require(rows[target] == after[target] and rows[dim] == after[dim], "Neighbor affected dimension")
    require(digest(g) == sha and digest(a) == BLANK, "A or G file changed")
    probe.log("pass", {"mode": mode, "control": control, "source_unchanged": True,
                       "copy": str(g), "sha256": sha, "active": "G", "saved_after_open": False})


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--run", required=True)
    p.add_argument("--pid", required=True, type=int)
    p.add_argument("--session", required=True)
    p.add_argument("--case", required=True, choices=("undo", "reopen"))
    opts = p.parse_args()
    require(re.fullmatch("m3[a-zA-Z0-9_-]{1,62}", opts.run), "Unexpected M3 run")
    log = ROOT / "reports/runs" / f"dimmore-{opts.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as output:
        case = DimensionCase(opts, output)
        with case.cad:
            try:
                exercise(case, opts.case)
            except Exception as error:
                case.log("stop", getattr(error, "response", str(error)))
                raise
    print("PASS", opts.case)
