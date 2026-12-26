"""M2 E01/Q02/T04. Synthetic C only. Prime once, then transform and undo once."""
import argparse
import math
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import Case, ROOT, require, make_request
from gcadai.operations import Operations
from gcad_engineering.geometry import centers


def check(test, mode):
    path = test.path("C")
    c = test.cad
    state = c.current(path)
    a = state["active"]
    t = a["target"]
    require(a["writeEnabled"] and a["unit"] == "mm" and not a["isReadOnly"] and a["cmdActive"] == 0,
            "Need C Lab session")
    ops = Operations(c, path)

    def snapshot():
        rows = Operations(c, path).read("query_entities")["result"]["entities"]
        model = test.lab("status")["model"]
        require([e["handle"] for e in rows] == [e["handle"] for e in model["entities"]], "Native handles")
        test.log("snapshot", rows)
        return rows

    rows = snapshot()
    marker = rows[0]
    require(marker["layer"] == "M2_C" and marker["start"] == [3000, 0, 0] and marker["end"] == [3000, 500, 0],
            "Not the C marker")
    specs = [dict(type="Line", start=[0, 0, 0], end=[80, 0, 0],
                  style_from={"handle": marker["handle"], "etag": marker["etag"]}),
             dict(type="Polyline", layer="0", vertices=[[0, 300, 0], [200, 300, 0], [400, 300, 0]],
                  closed=False, bulges=[1, 0, 0], widths=[[4, 6], [6, 8], [0, 0]]),
             dict(type="Polyline", layer="0", vertices=[[0, 0, 0], [300, 400, 0], [140, 520, 0], [-160, 120, 0]],
                  closed=True), dict(type="Circle", layer="0", center=[-350, 250, 5], radius=10)]
    if mode == "create":
        require(len(rows) == 1 and a["dbmod"] == 0, "Need a clean C")
        plan = ops.validate("create_entities_batch", {"entities": specs})
        expected = 4
    else:
        require(len(rows) == 5 and rows[1]["start"] == [0, 0, 0] and rows[1]["end"] == [80, 0, 0]
                and rows[1]["layer"] == "M2_C" and rows[2]["vertices"] == specs[1]["vertices"]
                and rows[2]["widths"] == specs[1]["widths"] and rows[2]["bulges"] == specs[1]["bulges"]
                and rows[3]["vertices"] == specs[2]["vertices"] and rows[4]["center"] == specs[3]["center"],
                "Unexpected source curves")

        def pin(i):
            return [{"handle": rows[i]["handle"], "etag": rows[i]["etag"]}]

        if mode == "vertices":
            patch = [{**pin(2)[0], "set": {"vertices": [[0, 300, 0], [200, 300, 0], [475, 300, 0]]}}]
            plan = ops.validate("update_entities_batch", {"updates": patch})
            expected = 1
        else:
            batch = [dict(op="rotate", targets=pin(1), center=[0, 0, 0], angle=90),
                     dict(op="scale", targets=pin(2), center=[0, 300, 0], factor=2)]
            plan = ops.validate("update_entities_batch", {"operations": batch})
            expected = 2
    test.log("preview", plan)
    require(plan["preview"]["affected_count"] == expected and snapshot() == rows, "Preflight")
    cursor = c.call("subscribe", target=t)["sequence"]
    ref = uuid4().hex
    test.log("pending", {"target": t, "ref": ref})

    def verify(reply):
        test.log("committed", reply)
        require(reply["data"]["verified"] and not reply["saved"] and reply["committed"], "Unknown result")
        after = snapshot()
        require(len(after) == 5 and after[0] == marker, "Wrong scope")
        line, path_row, rect, circle = after[1:]
        require(all(line[k] == marker[k] for k in ("color_index", "linetype", "linetype_scale", "lineweight", "layer")),
                "Style sample not preserved")
        if mode == "create":
            data = centers([circle, rect, path_row], tolerance=1e-7)
            test.log("centers", data)
            require([(x.get("x"), x.get("y"), x.get("z")) for x in data[:2]] == [(-350, 250, 5), (70, 260, 0)]
                    and data[2]["row"] == 3 and data[2]["error"] and math.isclose(rect["area"], 100000),
                    "Center or rejection row")
        else:
            require(after[3:] == rows[3:] and [r["handle"] for r in after] == [r["handle"] for r in rows], "Non-target")
        k = 2 if mode == "transform" else 1
        require(path_row["bulges"] == [1, 0, 0] and
                path_row["widths"] == [[4*k, 6*k], [6*k, 8*k], [0, 0]] and
                math.isclose(path_row["length"], (math.pi * 100 + 200) * k + (75 if mode == "vertices" else 0)),
                "Width, bulge or length mismatch")
        require(math.dist(line["end"], [0, 80, 0] if k == 2 else [80, 0, 0]) < 1e-7 and
                path_row["vertices"][-1] == [475 if mode == "vertices" else 400*k, 300, 0], "Edited endpoint")

    result = ops.apply(plan["validationId"], request_id=ref, verify=verify)
    require(result["ok"], f"Check {ref}")
    delta = c.call("changes", target=t, since=cursor)
    test.log("delta", delta)
    if mode != "create":
        require(c.current(path)["undoableRequestId"] == ref, "Undo unavailable")
        undo = make_request("undo", target=t, referenceId=ref)
        test.log("undo_request", undo)
        response = c.send(undo)
        test.log("undo", response)
        require(response["ok"] and response["data"]["verified"] and snapshot() == rows, "Undo mismatch")
    require(not delta["requiresReread"] and len(delta["changes"]) == 1 and
            {e["handle"] for e in delta["changes"][0]["objects"]} == set(result["data"]["receipt"]["handles"]),
            "Delta mismatch")
    test.log("pass", mode)
    print("PASS", mode)


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=["create", "vertices", "transform"])
    opts = ap.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", opts.run), "Run name")
    file = ROOT / "reports/runs" / f"curves-{opts.run}-{opts.case}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf8") as output:
        case = Case(opts.run, opts.pid, opts.session, output)
        with case.cad:
            check(case, opts.case)
