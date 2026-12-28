"""Controlled M3 native table acceptance on explicitly prepared project fixtures."""
import argparse
from hashlib import sha256
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
TEMPLATE = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"
SPEC = {
    "layer": "0", "position": [0, 100, 0],
    "row_heights": [16, 13, 15, 15], "column_widths": [48, 33, 38, 32, 30, 30],
    "cells": [
        ["支架材料表", "", "", "", "", ""],
        ["构件", "规格", "数量", "单位", "", ""],
        ["立柱", "Q355C", "2", "件", "", ""],
        ["斜梁", "Q235B", "1", "件", "", ""],
    ],
    "merges": [[0, 0, 0, 3]],
    "formats": [
        {"row": 0, "column": 0, "alignment": "MiddleCenter", "height": 5, "text_style": "Standard"},
        {"row": 2, "column": 2, "alignment": "MiddleRight", "height": 3.5},
    ],
}


def require(value, description):
    if not value:
        raise RuntimeError(description)


def exercise(args, f):
    base = ROOT / "sandbox/m2" / args.run
    alias = "C" if args.case == "paper" else "A"
    a = base / "A/同名测试.dwg"
    path = base / alias / a.name
    identity = json.loads((base / "start.json").read_text(encoding="utf8"))
    auth = json.loads((base / "lab/ready.json").read_text(encoding="utf8"))
    executable, = (base / "clients").glob("*/gcadai.exe")
    require(base.resolve(strict=True) == base and path.resolve(strict=True) == path and path.stat().st_nlink == 1
            and identity["controlled"] and identity["start"] == str(auth["startTicks"])
            and identity["pid"] == auth["pid"] == args.pid and importlib.util.find_spec("win32com") is None,
            "Unregistered trial")
    sys.path.insert(0, str(executable.parent / "src/gcadai-python"))
    from gcadai import Client, GcadError, make_request
    from gcadai.operations import Operations
    from gcadai.transport import Pipe

    def log(stage, value):
        print(json.dumps(dict(stage=stage, data=value), ensure_ascii=False, allow_nan=False), file=f, flush=True)

    def disk():
        return sha256(path.read_bytes()).hexdigest().upper()

    expected_hash = TEMPLATE if alias == "A" else Path(str(path) + ".sha256").read_text("ascii")
    require(disk() == expected_hash, "Fixture file changed")
    cad = Client.connect(pid=args.pid, session_id=args.session, timeout=45)
    cap = cad.call("capabilities")
    log("capabilities", cap)
    require(cap["controlledWrite"] and not cap["sandboxOnly"] and not cap["autoSave"] and
            cap["clientDirectory"] == str(executable.parent) and "read_table" in cap["methods"]
            and "trim_table" in cap["approvalMethods"] and "trim_table" not in cap["methods"], "Wrong edition")
    first = cad.current(str(path))
    log("bound", first)
    target = first["active"]["target"]
    require(first["pluginVersion"] == identity["version"] and all(
        d["path"] in (str(a), str(path)) for d in first["documents"]), "Foreign process or document")
    require(target["space"] == ("layout" if alias == "C" else "model"), "Wrong space")

    def state():
        s = cad.current(str(path))
        v = s["active"]
        require(v["target"] == target and s["activeDatabasePath"] == str(path) and not v["isReadOnly"]
                and v["cmdActive"] == 0 and v["tableWriteEnabled"] and v["unit"] == "mm"
                and not s["blocked"] and not s["pendingWriteId"] and not s["dispatchStalled"], "Inactive table scope")
        return v

    def native():
        cmd = [sys.executable, "-B", "-I", "-S", "-X", "utf8", str(ROOT / "tests/GcadAI.Lab/lab.py"),
               args.run, "audittables", alias]
        result = subprocess.run(cmd, capture_output=True, encoding="utf8", timeout=30)
        require(result.stdout, result.stderr[-400:])
        item = json.loads(result.stdout)
        log("independent", item)
        require(result.returncode == 0 and item["ok"], "Lab audit failed")
        result = item["result"]
        require(result["path"] == str(path), "Lab target switched")
        return result["tables"]

    def ops():
        return Operations(cad, str(path))

    def read(handle, data=None):
        t = ops().read("read_table", dict(handle=handle))["result"]
        log("read", t)
        rows = data if data is not None else native()
        source, = [q for q in rows if q["handle"] == handle and q["active"]]
        require(all(t[k] == source[k] for k in ("rows", "columns", "position", "layer", "space", "handle"))
                and t["table_style"] == source["tableStyle"] and t["column_widths"] == source["columnWidths"]
                and t["row_heights"] == source["rowHeights"] and t["etag"], "Different table identity or geometry")
        for cell, direct in zip(t["cells"], source["grid"], strict=True):
            require(all(cell[k] == direct[k] for k in ("row","column","text","alignment","height","style"))
                    and cell.get("merge_range") == direct["merge"], f"Cell discrepancy {direct}")
        return t

    def reject(method, params, codes):
        initial = state()
        try:
            ops().validate(method, params)
        except GcadError as e:
            log("refused", e.response)
            require(e.response["code"] in codes and e.response["committed"] is False, str(e))
        else:
            raise RuntimeError("An unsafe plan was accepted")
        require(state() == initial, "Refusal changed drawing")

    def submit(method, params):
        before = state()
        initial = native()
        op = ops()
        plan = op.validate(method, params)
        log("preflight", plan)
        require(plan["preview"]["affected_count"] == 1 and plan["preview"]["dry_run"] and
                not plan["preview"]["committed"] and native() == initial and before == state(), "Preview drift")
        key, rid = plan["validationId"], uuid4().hex
        consent = None
        if method == "trim_table":
            require(alias == "A" and plan["preview"]["removed_columns"] == [4, 5] and
                    plan["preview"]["empty_cells_checked"] == 8 and plan["approvalRequired"] and
                    plan["preview"]["source_handle"] == params["handle"], "Unexpected removal impact")
            req = make_request("apply", validationId=key, **op._fields(method, params, write=True))
            pipe = Pipe(cad.endpoint)
            try:
                rejected = json.loads(pipe.exchange(json.dumps(req).encode(), 15))
            finally:
                pipe.close()
            log("missing_consent", rejected)
            require(rejected["code"] == "APPROVAL_REQUIRED" and not rejected["committed"] and initial == native(),
                    "Unguarded deletion")
            consent = dict(decision="approve_once", method=method, validationId=key,
                           expectedPath=str(path), previewDigest=plan["previewDigest"])
        log("request", dict(requestId=rid, method=method, args=params))
        reply = op.apply(key, request_id=rid, approval=consent)
        log("apply", reply)
        require(reply["ok"] and reply["committed"] and not reply["saved"] and reply["data"]["verified"],
                f"Check request {rid}: {reply['code']} {reply['message']}")
        receipt = reply["data"]["receipt"]
        tab = read(receipt["handle"])
        require(tab["etag"] == receipt["etag"] and tab["space"] == receipt["space"], "Changed after apply")
        print(method, receipt["handle"], tab["rows"], tab["columns"], flush=True)
        return rid, tab, initial, receipt

    def undo(ref, original):
        state()
        require(cad.current(str(path))["undoableRequestId"] == ref, "Not eligible for U")
        r = cad.send(make_request("undo", target=target, referenceId=ref))
        log("undo", r)
        require(r["ok"] and r["data"]["verified"] and r["data"]["undone"] and not r["saved"],
                f"Undo failed {r.get('message')}")
        require(native() == original, "Undo did not restore all cells and dimensions")

    def image(bounds):
        r = cad.call("preview", target=target, window=bounds, coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"))
        log("preview", r)
        require(Path(r["path"]).read_bytes().startswith(b"\x89PNG"), "Missing native image")
        print(r["path"], flush=True)

    def pin(row):
        return dict(handle=row["handle"], etag=row["etag"])

    def matrix(row):
        return [cell["text"] for cell in row["cells"]]

    with cad:
        state()
        before = native()
        if args.case == "paper":
            require(len(before) == 2 and not first["active"]["writeEnabled"], "Expected two overlapping tables")
            model, paper = sorted(before, key=lambda x: x["active"])
            require(model["position"] == paper["position"] and model["space"] == "Model" and
                    paper["space"] == first["active"]["layout"], "Spaces or points differ")
            tab = read(paper["handle"], before)
            require(matrix(tab)[0] == "布局材料表" and matrix(tab)[10] == "240 mm" and
                    matrix(tab)[11] == "" and model["grid"][0]["text"] == "模型材料表", "Incorrect paper result")
            try:
                ops().read("read_table", dict(handle=model["handle"]))
            except GcadError as e:
                log("wrong_space", e.response)
                require(e.response["code"] == "NOT_FOUND", str(e))
            else:
                raise RuntimeError("Model table crossed paper boundary")
            rid, changed, initial, _ = submit("update_table", dict(**pin(tab),
                edits=[dict(row=2, column=2, before="240 mm", after="245 mm")]))
            require(matrix(changed)[10] == "245 mm" and next(t for t in native() if t["handle"] == model["handle"]) == model,
                    "Non-target change")
            undo(rid, initial)
        else:
            require(not before and first["active"]["documentCount"] == 1, "Expected the blank A model")
            rid, original, initial, _ = submit("create_table", SPEC)
            require(matrix(original) == sum(SPEC["cells"], []) and original["merges"] == SPEC["merges"] and
                    original["position"] == SPEC["position"] and original["column_widths"] == SPEC["column_widths"] and
                    original["row_heights"] == SPEC["row_heights"], "Wrong template")
            handle = original["handle"]
            partial = ops().read("read_table", dict(handle=handle,
                table_range=dict(row=2, column=1, rows=1, columns=2)))["result"]
            log("range", partial)
            require(partial["etag"] == original["etag"] and matrix(partial) == ["Q355C", "2"] and
                    partial["cells"][0]["row"] == 2 and partial["cells"][1]["column"] == 2, "Range read")
            prepared = pin(original)
            reject("update_table", dict(**prepared, edits=[dict(row=2,column=1,before="X",after="Q235B")]), {"STALE_CELL"})
            reject("update_table", dict(**prepared, edits=[dict(row=0,column=2,before="",after="X")]), {"MERGE_CONFLICT"})
            reject("trim_table", dict(**prepared, columns=[3,4,5]), {"MERGE_CONFLICT","NONEMPTY_COLUMN"})
            if args.case in ("format", "all", "formatted"):
                params = dict(**prepared, unmerges=SPEC["merges"], row_heights=[18,14,16,16],
                              column_widths=[52,38,38,32,30,30],
                              formats=[dict(row=2,column=2,height=4,alignment="MiddleCenter")])
                ref, edited, snapshot, _ = submit("update_table", params)
                require(not edited["merges"] and matrix(edited) == matrix(original)
                        and edited["cells"][14]["height"] == 4 and edited["cells"][14]["alignment"] == "MiddleCenter"
                        and edited["row_heights"] == params["row_heights"]
                        and edited["column_widths"] == params["column_widths"], "Formatting mismatch")
                reject("trim_table", dict(**pin(edited), columns=[3,4,5]), {"NONEMPTY_COLUMN"})
                if args.case == "formatted":
                    image([-8, 28, 229, 108])
                else:
                    undo(ref, snapshot)
            if args.case in ("trim", "all"):
                ref, narrow, snapshot, _ = submit("trim_table", dict(**prepared,columns=[4,5]))
                require(narrow["columns"] == 4 and [s for s in original["cells"] if s["column"] < 4] == narrow["cells"],
                        "Trim changed retained cells")
                undo(ref, snapshot)
            if args.case in ("copy", "all", "preview"):
                new_position = [255,100,0]
                edit = dict(row=2, column=1, before="Q355C", after="Q355D")
                fill = [dict(row=1, column=4, before="", after="批次"),
                        dict(row=2, column=4, before="", after="A-01")]
                ref, clone, snapshot, receipt = submit("copy_table", dict(**prepared, position=new_position,
                                                                         edits=[edit, *fill]))
                require(receipt["graphics_handle"] != receipt["source_graphics_handle"], "Shared graphics")
                expected = matrix(original)
                expected[13] = "Q355D"
                expected[10], expected[16] = "批次", "A-01"
                for i, (left, right) in enumerate(zip(original["cells"], clone["cells"], strict=True)):
                    if i not in (10, 13, 16):
                        require(left == right, "Unselected cell or format drifted")
                require(matrix(clone) == expected and clone["position"] == new_position and clone["handle"] != handle
                        and read(handle) == original, "Copy drift")
                if args.case == "preview":
                    image([-10, 25, 476, 115])
                else:
                    undo(ref, snapshot)
            if args.case not in ("preview", "formatted"):
                require(read(handle) == original, "Template not restored")
                image([-8, 32, 219, 108])
        require(disk() == expected_hash and not cad.current(str(path))["blocked"], "Source changed")
        log("pass", args.case)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--case", choices=("all","paper","format","trim","copy","preview","formatted"), default="all")
    args = parser.parse_args()
    require(re.fullmatch("m3[a-zA-Z0-9_-]{1,46}", args.run), "Project fixtures only")
    report = ROOT / "reports/runs" / f"table-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf8") as f:
        try:
            exercise(args, f)
        except Exception as exc:
            print(json.dumps({"stage":"failed","message":str(exc)},ensure_ascii=False),file=f)
            raise
    print("PASS",args.case)
