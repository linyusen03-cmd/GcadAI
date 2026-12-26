"""Opt-in live Lab E checks. Not a record of host acceptance. Never open or switch drawings."""
import argparse
import json
import math
from pathlib import Path
import re
import subprocess
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai import Client, make_request
from gcadai.operations import Operations


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def near(a, b):
    return len(a) == len(b) and all(math.isclose(x, y, rel_tol=0, abs_tol=1e-8) for x, y in zip(a, b))


class Lab:
    def __init__(self, args, alias, client, log):
        self.run, self.alias, self.cad, self.log = args.run, alias, client, log
        base = ROOT / "sandbox/m2" / args.run
        path = base / alias / "同名测试.dwg"
        self.path = str(path)
        require(path.resolve(strict=True) == path and path.is_file() and path.stat().st_nlink == 1, "Fixture path")
        ready = json.loads((base / "lab/ready.json").read_text(encoding="utf-8"))
        require(ready["pid"] == args.pid == client.endpoint.pid and client.endpoint.session_id == args.session,
                "Wrong Lab process")
        cap = client.call("capabilities")
        self.log("capabilities", cap)
        require(cap["protocol"] == 2 and cap["sandboxOnly"] and not cap["inspectionOnly"], "Not a Lab endpoint")
        self.allowed = set(cap["testPaths"])
        require(any(self.allowed == {str(base / k / path.name) for k in keys}
                    for keys in ("ABCDEF", "ABCDEFG")), "Unexpected test paths")
        self.target = self.state()["active"]["target"].copy()
        self.ops = Operations(client, self.path)

    def state(self, write=False):
        state = self.cad.current(self.path)
        self.log("status", state)
        a = state["active"]
        expected = (4, "mm") if self.alias == "E" else (6, "m")
        require((a["insunits"], a["unit"]) == expected and a["target"]["space"] == "model"
                and a["cmdActive"] == 0 and a["quiescent"] and a["editorQuiescent"]
                and not a["isReadOnly"] and not state["blocked"] and not state["dispatchStalled"]
                and all(d["path"] in self.allowed and d["named"] for d in state["documents"]), "Unsafe state")
        if write:
            require(self.alias == "E" and a["writeEnabled"] and a["undoRecording"]
                    and state["pendingWriteId"] is None and a["target"] == self.target, "No E write permission")
        return state

    def audit(self):
        state = self.state()
        args = [sys.executable, "-I", "-B", "-S", "-X", "utf8", str(ROOT / "tests/GcadAI.Lab/lab.py"),
                self.run, "audit", self.alias]
        result = subprocess.run(args, capture_output=True, encoding="utf-8", timeout=70)
        require(result.stdout, "No audit receipt. Inspect original request before continuing.")
        receipt = json.loads(result.stdout)
        self.log("audit", receipt)
        require(result.returncode == 0 and receipt["ok"], "Audit failed")
        data = receipt["result"]
        a = state["active"]
        require(data["path"] == self.path and not data["readOnly"] and data["dbmod"] == a["dbmod"]
                and data["currentLayer"] == state["summary"]["currentLayer"] and near(data["ucs"], a["ucs"]),
                "Lab and plugin state disagree")
        return data

    def read(self, method, **params):
        start = time.perf_counter()
        data = self.ops.read(method, params)
        self.log(method, {"seconds": time.perf_counter() - start, "args": params, "data": data})
        result = data["result"]
        require(result["document_id"] == self.target["documentId"] and result["space"] == "Model"
                and result["insunits"] == (4 if self.alias == "E" else 6), "Wrong read binding")
        return result


def main(alias, execute):
    parser = argparse.ArgumentParser(description=f"Opt-in Lab {alias} checks. Requires {alias} already active.")
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("case", choices=("inspect", "attributes", "isolate") if alias == "E" else ("inspect",))
    args = parser.parse_args()
    require(re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", args.run) and re.fullmatch(r"[0-9a-f]{32}", args.session)
            and args.pid > 0, "Explicit run, PID and session required")
    evidence = ROOT / "reports/runs" / f"lab-{args.run}-{alias}-{args.case}-{uuid4().hex}.jsonl"
    print(evidence, flush=True)
    with evidence.open("x", encoding="utf-8") as out:
        def log(stage, data):
            out.write(json.dumps({"time": time.time(), "stage": stage, "data": data},
                                 allow_nan=False, ensure_ascii=False) + "\n")
            out.flush()

        log("requested", vars(args))
        try:
            with Client.connect(pid=args.pid, session_id=args.session, timeout=60) as client:
                execute(Lab(args, alias, client, log), args.case)
        except Exception as exc:
            log("failed", {"type": type(exc).__name__, "message": str(exc),
                           "requestId": getattr(exc, "request_id", None)})
            raise
        log("pass", args.case)
    print("PASS", args.case)


def check_dimension(path, dim, local, wcs):
    # Derived independently from the two specified insertions. Dimension values
    # remain in the definition's units even when instance geometry is scaled.
    # GstarCAD may project the supplied annotation point onto the second extension
    # line. Its coordinate along the dimension line does not define that line.
    x = dim["dimLinePoint"][0]
    require(math.isfinite(x), "Non-finite dimension location")
    if path["position"] == [500, 1000, 0]:
        a, b, p, span = [482, 1030, 0], [452, 1030, 0], [485 - 3*x, 1042, 0], 30
    else:
        require(path["position"] == [1000, 1000, 0], "Unexpected annotated placement")
        a, b, p, span = [990, 994, 0], [990, 984, 0], [986, 995 - x, 0], 10
    require(dim["style"] == local["dim_style"] == "ISO-25" and dim["layer"] == local["layer"] == "0"
            and dim["scale"] == local["dim_scale"] and dim["factor"] == local["dim_lfac"] == 1
            and dim["text"] == local["text"] and dim["text"] in ("", None, "<>"), "Dimension style or text")
    require(near(dim["start"], [1, 0, 0]) and near(dim["end"], [11, 0, 0])
            and near(dim["dimLinePoint"], [x, -4, 0]) and near(local["dim_line_point"], dim["dimLinePoint"])
            and near([dim["measurement"], local["measurement"], math.dist(dim["start"], dim["end"])],
                     [10, 10, 10]), "Dimension local geometry or value")
    require(near(dim["wcsStart"], a) and near(dim["wcsEnd"], b) and near(dim["wcsDimLinePoint"], p)
            and near(wcs["dim_line_point"], p) and near([math.dist(dim["wcsStart"], dim["wcsEnd"])], [span]),
            "Dimension instance geometry")


def nested(lab, path, indirect):
    result = lab.read("read_block", path=path["path"], include_impact=True)
    kinds = sorted(m["type"] for m in path["members"])
    require(kinds in (["Line", "Text"], ["AlignedDimension", "Line", "Text"]), "Wrong leaf members")
    require([s["reference"] for s in result["path"]] == path["path"]
            and [s["definition"] for s in result["path"]] == path["definitions"]
            and [s["name"] for s in result["path"]] == path["names"]
            and result["impact"]["direct_count"] == 1 and result["impact"]["indirect_count"] == indirect
            and result["count"] == len(result["members"]) == len(path["members"]), "Nested scope")
    for step, matrix in zip(result["path"], path["transforms"]):
        require(near(step["to_parent"], matrix), "Nested transform")
    for member in path["members"]:
        actual = next(r for r in result["members"] if r["local"]["handle"] == member["handle"])
        local = actual["local"]
        require(local["type"] == member["type"] and bool(local["etag"]), "Nested type or tag")
        if member["type"] == "Text":
            require(local["text"] == member["text"], "Leaf text")
        elif member["type"] == "AlignedDimension":
            check_dimension(path, member, local, actual["wcs_points"])
        for key in ("position",) if member["type"] == "Text" else ("start", "end"):
            require(near(member[key], local[key]) and
                    near(member["wcs" + key.title()], actual["wcs_points"][key]), "Nested WCS mismatch")
    return result


def baseline(lab):
    data = lab.audit()
    rows = data["rows"]
    require(data["unit"] == "Millimeters" and data["count"] == 1002 and len(rows) == 1000
            and len(data["paths"]) == 2 and len({r["definition"] for r in rows}) == 1, "Wrong E fixture")
    ids = {r["id"]: r for r in rows}
    require(len(ids) == 1000 and len({r[k] for r in rows for k in ("handle", "idHandle", "keepHandle")}) == 3000,
            "Duplicate identifiers")
    for i in range(1000):
        r = ids[f"ID-{i+1:04d}"]
        require(r["keep"] == f"KEEP-{i+1:04d}" and r["name"] == "M24_TAGGED"
                and r["position"] == [100 * (i % 40), 30 * (i // 40), 0], "Unexpected attribute baseline")
    query = lab.read("query_entities", block_names=["M24_TAGGED"], limit=1000,
                     fields=["attributes", "etag", "name", "position", "layer"])
    native = {r["handle"]: r for r in query["entities"]}
    require(query["count"] == len(native) == 1000 and query["next_offset"] is None, "Incomplete attribute read")
    for r in rows:
        x = native[r["handle"]]
        attrs = {a["tag"]: (a["text"], a["handle"]) for a in x["attributes"]}
        require(attrs == {"ID": (r["id"], r["idHandle"]), "KEEP": (r["keep"], r["keepHandle"])}
                and len(x["attributes"]) == 2 and x["name"] == r["name"] and x["position"] == r["position"]
                and x["layer"] == r["layer"] and x["etag"], "Independent attribute mismatch")
    first, second = sorted(data["paths"], key=lambda p: p["position"])
    require(first["position"] == [500, 1000, 0] and second["position"] == [1000, 1000, 0]
            and first["names"] == second["names"] == ["M24_OUTER", "M24_INNER"]
            and first["definitions"] == second["definitions"] and first["path"][1] == second["path"][1],
            "Expected shared two-level block references")
    selected = nested(lab, first, 2)
    other = nested(lab, second, 2)
    require([m["local"] for m in selected["members"]] == [m["local"] for m in other["members"]],
            "Shared leaf definition differs between insertions")
    lab.log("leaf_baseline", {"memberCount": selected["count"], "annotated": selected["count"] == 3})
    for path, start, end, label in ((first, [482, 1024, 0], [452, 1024, 0], [479, 1015, 0]),
                                    (second, [992, 994, 0], [992, 984, 0], [995, 993, 0])):
        members = {m["type"]: m for m in path["members"]}
        require(near(members["Line"]["wcsStart"], start) and near(members["Line"]["wcsEnd"], end)
                and near(members["Text"]["wcsPosition"], label) and members["Text"]["text"] == "LEAF",
                "Nested fixture geometry")
    return data, ids, native, first, second, selected, other


def run_blocks(lab, mode):
    before, ids, native, first, second, selected, other = baseline(lab)
    if mode == "inspect":
        return
    require(mode in ("attributes", "isolate"), "Explicit write case required")
    if mode == "attributes":
        method = "update_entities_batch"
        changes = {ids[f"ID-{i:04d}"]["handle"]: f"EDIT-{i:04d}" for i in range(1, 201)}
        args = {"updates": [{"handle": h, "etag": native[h]["etag"], "set": {"attributes": {"ID": value}}}
                            for h, value in changes.items()]}
        targets = set(changes)
    else:
        method = "isolate_block"
        text = next(m["local"] for m in selected["members"] if m["local"]["type"] == "Text")
        names = ["M24_OUTER_ONLY", "M24_INNER_ONLY"]
        args = {"path": first["path"], "impact_etag": selected["impact_etag"], "new_names": names,
                "updates": [{"handle": text["handle"], "etag": text["etag"], "set": {"text": "LEAF-ONLY"}}]}
        targets = {first["path"][0]}
    initial = lab.state(True)["active"]
    plan = lab.ops.validate(method, args)
    lab.log("preview", plan)
    preview = plan["preview"]
    require(preview["dry_run"] and not preview["committed"] and preview["count"] == preview["affected_count"]
            == len(targets) and preview["document_id"] == lab.target["documentId"], "Unexpected preview scope")
    if mode == "isolate":
        require(preview["mode"] == "isolate_instance" and preview["impact"] == selected["impact"]
                and preview["new_names"] == names, "Unexpected isolation scope")
    current = lab.state(True)["active"]
    require(initial["revision"] == current["revision"] and initial["dbmod"] == current["dbmod"]
            and lab.audit()["digest"] == before["digest"], "Preview changed fixture")

    def verify(reply):
        lab.log("commit", reply)
        receipt = reply["data"]["receipt"]
        require(reply["data"]["verified"] and reply["data"]["changed"] and not reply["saved"]
                and receipt["plan_id"] == plan["validationId"] and receipt["committed"]
                and receipt["document_id"] == lab.target["documentId"] and set(receipt["handles"]) == targets
                and receipt["affected_count"] == receipt["count"] == len(targets), "Unexpected receipt")
        after = lab.audit()
        require(after["count"] == 1002 and after["dbmod"] & 1, "Model count or dirty state")
        if mode == "attributes":
            expected = {r["handle"]: {**r, "id": changes.get(r["handle"], r["id"])} for r in before["rows"]}
            require(len(after["rows"]) == 1000 and {r["handle"]: r for r in after["rows"]} == expected
                    and after["paths"] == before["paths"], "Unexpected attribute, position, handle or definition")
            return
        require(after["rows"] == before["rows"] and len(after["paths"]) == 2, "Unrelated blocks changed")
        changed, untouched = sorted(after["paths"], key=lambda p: p["position"])
        require(untouched == second and changed["path"] == receipt["new_path"]
                and changed["path"][0] == first["path"][0] and changed["path"][1] != first["path"][1]
                and changed["names"] == names and changed["transforms"] == first["transforms"]
                and set(changed["definitions"]).isdisjoint(first["definitions"]), "Isolation or transform mismatch")
        lab.ops = Operations(lab.cad, lab.path)
        old = nested(lab, untouched, 1)
        require(old["impact"]["definitions"] == other["impact"]["definitions"] and
                old["members"] == other["members"], "Shared definition or original member changed")
        isolated = nested(lab, changed, 1)
        require(isolated["count"] == selected["count"], "Clone member count changed")
        for origin in first["members"]:
            clone = next(m for m in changed["members"] if m["type"] == origin["type"])
            intended = {**origin, "handle": clone["handle"]}
            if origin["type"] == "Text":
                intended["text"] = "LEAF-ONLY"
                require(receipt["member_map"][origin["handle"]] == clone["handle"], "Wrong cloned member")
            elif origin["type"] == "AlignedDimension":
                def dimension_state(result):
                    row = next(m for m in result["members"] if m["local"]["type"] == "AlignedDimension")
                    fields = {k: v for k, v in row["local"].items() if k not in ("handle", "etag")}
                    return fields, row["wcs_points"]
                require(dimension_state(isolated) == dimension_state(selected)
                        and origin["handle"] not in receipt["member_map"], "Untargeted dimension changed")
            require(origin["handle"] != clone["handle"] and clone == intended, "Clone geometry or text changed")

    rid = uuid4().hex
    lab.log("prepared", {"requestId": rid, "target": lab.target, "method": method, "args": args})
    result = lab.ops.apply(plan["validationId"], request_id=rid, verify=verify)
    lab.log("confirmed", result)
    require(result["ok"] and not result.get("replayed"), f"Stop and inspect {rid}")
    require(lab.state(True)["undoableRequestId"] == rid, "Undo lease no longer valid")
    undo = make_request("undo", target=lab.target, referenceId=rid)
    lab.log("undo_request", undo)

    def verify_undo(reply):
        lab.log("undo", reply)
        require(reply["data"]["undone"] and reply["data"]["verified"] and reply["data"]["referenceId"] == rid,
                "Wrong undo result")
        lab.ops = Operations(lab.cad, lab.path)
        restored, _, blocks, _, _, one, two = baseline(lab)
        require(restored["digest"] == before["digest"] and blocks == native and one == selected and two == other,
                "Baseline not restored by one U")

    response = lab.cad.send(undo, verify=verify_undo)
    lab.log("undo_confirmed", response)
    require(response["ok"] and not response.get("replayed"), "Undo not confirmed")


if __name__ == "__main__":
    main("E", run_blocks)
