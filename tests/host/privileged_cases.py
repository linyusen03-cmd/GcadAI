"""Explicit Lab acceptance cases. No host launch, switching, cleanup or automatic retries."""
import argparse
from copy import deepcopy
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time
from uuid import uuid4

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
from block_cases import ROOT, Lab, baseline, near, nested, require
from parameters import Case as FrameCase, Frame, GROUP_ID, model
from gcadai import Client, make_request
from gcadai.operations import Operations


# Source drawing, required capability, grant file stem, authorized destination.
PROFILES = {
    "shared": ("E", "sharedPath", "shared", "E"),
    "erase": ("A", "erasePath", "erase", "A"),
    "copy": ("D", "copyDestination", "export", "G"),
}


class Trial:
    def __init__(self, args, client, log):
        self.args, self.cad, self.log = args, client, log
        source, self.capability, stem, alias = PROFILES[args.case]
        self.base = ROOT / "sandbox/m2" / args.run
        self.path = self.base / source / "同名测试.dwg"
        self.dest = self.base / alias / self.path.name
        self.grant = self.base / "lab" / (stem + ".local")
        ready = self.base / "lab/ready.json"
        for item in (self.path, ready, self.grant):
            require(item.resolve(strict=True) == item and item.is_file() and item.stat().st_nlink == 1,
                    "Wrong fixture, ready record or grant path")
        identity = json.loads(ready.read_text(encoding="utf-8"))
        require(client.endpoint.pid == identity["pid"] == args.pid and client.endpoint.session_id == args.session,
                "Unexpected process or session")
        self.expected = f"{args.pid}:{identity['startTicks']}:{alias}".encode("ascii")
        self.authorize()
        self.source = Lab(args, source, client, log) if source == "E" else FrameCase(client, self.path, log)
        self.target = self.source.target.copy()
        self.state(True)

    def authorize(self):
        cap = self.cad.call("capabilities")
        self.log("capabilities", cap)
        require(cap["protocol"] == 2 and cap["sandboxOnly"] is True and cap["inspectionOnly"] is False
                and cap.get(self.capability) == str(self.dest) and not cap["blocked"]
                and cap["pendingWriteId"] is None and self.grant.resolve(strict=True) == self.grant
                and self.grant.read_bytes() == self.expected, "Dedicated grant or capability missing")
        self.paths = set(cap["testPaths"])
        require(str(self.dest) in self.paths and any(self.paths == {str(self.base / k / self.path.name) for k in keys}
                for keys in ("ABCDEF", "ABCDEFG")), "Wrong temporary allowlist")
        if self.args.case == "copy":
            require("export_copy" in cap["actions"], "Export unavailable")
        else:
            required = ({"inspect_shared_block", "update_shared_definition"} if self.args.case == "shared"
                        else {"create_entities_batch", "erase_markers"})
            require(required <= set(cap["methods"]), "Required methods unavailable")

    def state(self, write=False):
        if write:
            self.authorize()
        state = self.source.state(write)
        active = state["active"]
        require(active["target"] == self.target and active["quiescent"] and active["editorQuiescent"]
                and not active["isReadOnly"] and not state["dispatchStalled"]
                and all(d["path"] in self.paths and d["named"] for d in state["documents"]), "Unstable source")
        return state

    def status(self):
        p = subprocess.run([sys.executable, "-I", "-B", "-S", "-X", "utf8", str(ROOT / "tests/GcadAI.Lab/lab.py"),
                            self.args.run, "status"], capture_output=True, encoding="utf-8", timeout=30)
        require(p.returncode == 0 and p.stdout, "Independent status failed")
        report = json.loads(p.stdout)
        self.log("lab.status", report)
        require(report["ok"], "Missing Lab evidence")
        result = report["result"]
        state = self.state()
        native = result["model"]
        require(result["active"] == native["path"] == str(self.path)
                and set(result["opened"].values()) == {d["path"] for d in state["documents"]}
                and native["dbmod"] == state["active"]["dbmod"] and not native["readOnly"], "Lab mismatch")
        return native

    def ops(self):
        return Operations(self.cad, str(self.path))

    def submit(self, ops, method, args, count, review, check):
        before = self.state(True)["active"]
        plan = ops.validate(method, args)
        self.log("dry_run", plan)
        preview = plan["preview"]
        require(preview["dry_run"] and not preview["committed"] and preview["document_id"] == self.target["documentId"]
                and preview["space"] == "Model" and preview["count"] == preview["affected_count"] == count,
                "Wrong preflight scope")
        review(preview)
        current = self.state(True)["active"]
        require(before["dbmod"] == current["dbmod"] and before["revision"] == current["revision"],
                "Preflight changed the model")
        rid = uuid4().hex
        self.log("prepared", {"requestId": rid, "target": self.target, "method": method, "args": args})

        def verify(result):
            self.log("committed", result)
            r = result["data"]["receipt"]
            require(result["requestId"] == rid and result["committed"] and not result["saved"]
                    and result["data"]["verified"] and result["data"]["changed"] and r["committed"]
                    and r["plan_id"] == plan["validationId"] and r["document_id"] == self.target["documentId"]
                    and r["count"] == r["affected_count"] == count, "Invalid committed result")
            check(r)

        reply = ops.apply(plan["validationId"], request_id=rid, verify=verify)
        self.log("apply", reply)
        require(reply["ok"] and not reply.get("replayed"), f"Stop. Inspect original request {rid}.")
        return rid

    def undo(self, rid, check):
        require(self.state(True)["undoableRequestId"] == rid, "Undo eligibility lost")
        request = make_request("undo", target=self.target, referenceId=rid)
        self.log("undo_request", request)

        def verify(reply):
            self.log("undo", reply)
            data = reply["data"]
            require(data["verified"] and data["undone"] and data["referenceId"] == rid, "Wrong undo")
            check()

        reply = self.cad.send(request, verify=verify)
        self.log("undo_confirmed", reply)
        require(reply["ok"] and not reply.get("replayed"), "Undo not confirmed. Do not repeat.")


def shared(t):
    lab = t.source
    before, _, blocks, one, two, selected, other = baseline(lab)
    path = one["path"]
    roots = {path[0], two["path"][0]}

    def inspect(ops):
        scope = ops.read("inspect_shared_block", {"path": path})["result"]
        t.log("scope", scope)
        graph = scope["graph"]
        require(graph["document_id"] == t.target["documentId"] and graph["space"] == "Model"
                and graph["insunits"] == 4 and graph["path"] == path and graph["name"] == "M24_INNER"
                and graph["definition"] == one["definitions"][1] and set(graph["definitions"]) == set(one["definitions"])
                and graph["direct_count"] == 1 and graph["indirect_count"] == graph["instance_count"] == 2
                and graph["root_count"] == 2 and set(graph["direct"]) == {path[1]}
                and set(graph["indirect"]) == set(graph["roots"]) == roots
                and set(scope["wcs"]) == {"/".join(p["path"]) for p in (one, two)}, "Unexpected sharing")
        return scope

    original = inspect(lab.ops)
    graph = original["graph"]
    line, text = (next(m["handle"] for m in one["members"] if m["type"] == kind) for kind in ("Line", "Text"))
    witnesses = [item for item in one["members"] if item["type"] == "AlignedDimension"]
    require(set(original["members"]) == {line, text, *(item["handle"] for item in witnesses)}
            and original["members"][line]["end"] == [11, 2, 0]
            and original["members"][text]["text"] == "LEAF", "Unexpected leaf")
    changes = {line: {"end": [15, 2, 0]}, text: {"text": "LEAF-SHARED"}}
    args = {"path": path, "definition": graph["definition"], "confirm_name": graph["name"],
            "scope": original, "mode": "shared_definition",
            "updates": [{"handle": h, "etag": original["members"][h]["etag"], "set": values}
                        for h, values in changes.items()]}

    def geometry(members, world):
        require(members[line]["end"] == [15, 2, 0] and members[text]["text"] == "LEAF-SHARED", "Local edit")
        for p, end in ((one, [440, 1024, 0]), (two, [992, 980, 0])):
            key = "/".join(p["path"])
            rows = world[key]
            for item in witnesses:
                h = item["handle"]
                require(members[h] == original["members"][h] and rows[h] == original["wcs"][key][h],
                        "An unselected dimension changed")
            require(near(rows[line]["end"], end) and rows[line]["start"] == original["wcs"][key][line]["start"]
                    and rows[text] == {**original["wcs"][key][text], "text": "LEAF-SHARED"}, "Unexpected WCS")

    def review(preview):
        require(preview["scope"] == original and set(preview["changed_members"]) == changes.keys()
                and preview["mode"] == "shared_definition" and lab.audit()["digest"] == before["digest"],
                "Scope changed during preflight")
        geometry(preview["expected_members"], preview["expected_wcs"])

    def check(receipt):
        require(set(receipt["handles"]) == roots and set(receipt["changed_members"]) == changes.keys()
                and receipt["definition"] == graph["definition"] and receipt["before_etag"] != receipt["after_etag"],
                "Unexpected modified objects")
        lab.ops = t.ops()
        after = inspect(lab.ops)
        require(after["graph"] == graph, "Sharing or transforms changed")
        geometry(after["members"], after["wcs"])
        actual = lab.audit()
        require(actual["rows"] == before["rows"] and actual["count"] == 1002 and len(actual["paths"]) == 2,
                "Unrelated references changed")
        for p, end in ((one, [440, 1024, 0]), (two, [992, 980, 0])):
            updated = next(x for x in actual["paths"] if x["path"] == p["path"])
            expected = deepcopy(p)
            for member in expected["members"]:
                member.update(changes.get(member["handle"], {}))
                if member["type"] == "Line":
                    member["wcsEnd"] = next(x["wcsEnd"] for x in updated["members"] if x["handle"] == line)
                    require(near(member["wcsEnd"], end), "Unexpected transformed endpoint")
            require(updated == expected, "Independent path mismatch")
            nested(lab, updated, 2)

    def restored():
        lab.ops = t.ops()
        data, _, native, _, _, first, second = baseline(lab)
        require(data["digest"] == before["digest"] and native == blocks and first == selected and second == other
                and inspect(lab.ops) == original, "Original shared scope not restored")

    t.undo(t.submit(lab.ops, "update_shared_definition", args, 2, review, check), restored)


def erase(t):
    layer = "M2_ERASE_TEST"
    ops = t.ops()
    require(not model(ops) and t.status()["count"] == 0 and
            ops.read("get_layers", {"names": [layer]})["result"]["count"] == 0, "Require blank A and fresh layer")
    entities = [{"type": "Circle", "layer": layer, "center": [x, 100, 0], "radius": 25} for x in (100, 300)]
    entities.append({"type": "Line", "layer": "0", "start": [0, 0, 0], "end": [400, 0, 0]})

    def read():
        rows = model(t.ops())
        t.log("model", rows)
        lab = t.status()
        native = {e["handle"]: e for e in lab["entities"]}
        require(len(rows) == len(native) == lab["count"], "Marker counts")
        for row in rows:
            e = native[row["handle"]]
            require(e["layer"] == row["layer"] and e["type"] == row["type"] and
                    all(row[k] == value for k, value in e["feature"].items()), "Lab geometry mismatch")
        return {r["handle"]: r for r in rows}

    created_rows = {}

    def created(receipt):
        rows = read()
        require(len(rows) == len(receipt["handles"]) == 3 and set(rows) == set(receipt["handles"]),
                "Wrong create count")
        for handle, requested in zip(receipt["handles"], entities):
            require(all(rows[handle][key] == value for key, value in requested.items()), "Unexpected marker")
            created_rows[handle] = rows[handle]

    def check_setup(preview):
        require(preview["new_layers"] == [layer] and preview["by_type"] == {"Circle": 2, "Line": 1}
                and t.status()["count"] == 0, "Setup scope")

    t.submit(ops, "create_entities_batch", {"new_layers": [{"name": layer, "color_index": 3}],
                                           "entities": entities}, 3, check_setup, created)
    ops = t.ops()
    before = read()
    require(before == created_rows, "New fixture changed before erase preflight")
    if t.args.abort_after_first:
        cursor = t.cad.call("subscribe", target=t.target)["sequence"]
        pinned = [{"handle": key, "etag": row["etag"]} for key, row in before.items() if row["type"] == "Circle"]
        require(len(pinned) == 2, "Require two test circles")
        aborted = ops.validate("erase_markers", dict(mode="erase_markers", targets=pinned, confirm_count=2,
                                                      abort_after_first=True))
        t.log("injection_preview", aborted)
        require(aborted["preview"]["targets"] == list(before.values())[:2] and read() == before,
                "Incorrect failure-injection plan")
        t.state(True)
        rid = uuid4().hex
        t.log("injection_request", {"requestId": rid})
        rejected = ops.apply(aborted["validationId"], request_id=rid)
        t.log("injected", rejected)
        require(rejected["code"] == "TEST_ABORT_AFTER_ERASE" and rejected["committed"] is False
                and not rejected["saved"] and read() == before, "Removal did not roll back")
        changes = t.cad.call("changes", target=t.target, since=cursor)
        t.log("rollback_changes", changes)
        require(not changes["changes"] and t.state(True)["active"]["writeEnabled"],
                "Phantom changes after rollback or host locked")
        ops = t.ops()
    victim = next(iter(created_rows))
    remaining = {h: row for h, row in before.items() if h != victim}
    args = {"mode": "erase_markers", "confirm_count": 1, "targets": [{"handle": victim, "etag": before[victim]["etag"]}]}

    def review(preview):
        require(preview["confirm_count"] == 1 and preview["targets"] == [before[victim]]
                and preview["model_count_before"] == 3 and preview["model_count_after"] == 2 and read() == before,
                "Dry run failed target or original-value checks")

    def check(receipt):
        require(receipt["deleted"] == 1 and receipt["handles"] == [victim] and read() == remaining, "Erase mismatch")

    def restored():
        require(read() == before, "One U did not restore all original handles and values")

    t.undo(t.submit(ops, "erase_markers", args, 1, review, check), restored)


def export_copy(t):
    dest = t.dest
    sidecar = Path(str(dest) + ".sha256")
    require(dest.parent.resolve(strict=True) == dest.parent and dest.parent.is_dir()
            and not os.path.lexists(dest) and not os.path.lexists(sidecar), "G already exists or redirected")
    ops = t.ops()
    initial = t.state(True)["active"]
    group, rows = t.source.read(ops, Frame())
    native = t.status()
    require(group["group_id"] == GROUP_ID == "rack-01" and native["count"] == len(rows) == 4
            and {r["handle"] for r in native["entities"]} == {r["handle"] for r in rows}, "D frame mismatch")
    current = t.state(True)["active"]
    require(current["revision"] == initial["revision"] and current["dbmod"] == initial["dbmod"], "D changed")
    args = {"document_id": t.target["documentId"], "if_revision": current["revision"], "space": "Model",
            "group_id": GROUP_ID, "group_etag": group["group_etag"], "destination": str(dest)}
    request = make_request("export_copy", target=t.target, method="frame_copy", args=args)
    t.log("export_request", request)
    response = t.cad.send(request)
    t.log("export_reply", response)
    require(response["ok"] and not response.get("replayed") and
            all(response.get(k) == v for k, v in t.target.items()), "Unconfirmed copy. Do not retry.")
    result = response["data"]
    require(result["source"] == str(t.path) and result["destination"] == str(dest)
            and result["exported"] and result["verified"] and not result["sourceSaved"]
            and result["groupId"] == GROUP_ID and result["groupEtag"] == group["group_etag"]
            and result["count"] == 4 and set(result["handles"]) == {r["handle"] for r in rows}
            and result["dbmodBefore"] == result["dbmodAfter"] == initial["dbmod"], "Wrong export evidence")
    for file in (dest, sidecar):
        require(file.resolve(strict=True) == file and file.is_file() and file.stat().st_nlink == 1, "Unsafe G output")
    require(6 < dest.stat().st_size < 4194304 and sidecar.stat().st_size == 64, "Unexpected output size")
    digest = hashlib.sha256(dest.read_bytes()).hexdigest().upper()
    require(sidecar.read_bytes() == digest.encode("ascii") and digest == result["sha256"], "G digest mismatch")
    require(t.status() == native and t.source.read(t.ops(), Frame()) == (group, rows), "D differs after copy")
    t.log("verified_G_bytes", {"destination": str(dest), "sha256": digest})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("case", choices=tuple(PROFILES))
    parser.add_argument("--abort-after-first", action="store_true",
                        help="Lab-only removal failure and independent rollback verification")
    args = parser.parse_args()
    require(re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", args.run) and re.fullmatch(r"[0-9a-f]{32}", args.session)
            and args.pid > 0, "Expected exact run, PID and session")
    out = ROOT / "reports/runs" / f"privileged-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(out, flush=True)
    with out.open("x", encoding="utf-8") as evidence:
        def log(stage, data):
            evidence.write(json.dumps({"time": time.time(), "stage": stage, "data": data}, ensure_ascii=False,
                                      allow_nan=False) + "\n")
            evidence.flush()

        log("requested", vars(args))
        try:
            with Client.connect(pid=args.pid, session_id=args.session, timeout=60) as client:
                {"shared": shared, "erase": erase, "copy": export_copy}[args.case](Trial(args, client, log))
        except Exception as exc:
            log("failed", {"type": type(exc).__name__, "message": str(exc)})
            raise
        log("pass", args.case)
    print("PASS", args.case)


if __name__ == "__main__":
    main()
