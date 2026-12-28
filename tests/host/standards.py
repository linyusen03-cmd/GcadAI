"""Inspect generated B/C drawings. Only non-mutating requests and B's PNG preview are sent."""
import argparse
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import Case, ROOT, Pipe, make_request, require
from gcadai import GcadError
from gcadai.operations import Operations

UNITS = dict(frame="WCS", unit="mm", angleUnit="deg")


def standards(test):
    path = test.path("B")
    state = test.cad.current(path)["active"]
    t = state["target"]
    require(state["writeEnabled"] and state["unit"] == "mm" and state["cmdActive"] == 0, "Need idle B")
    base = test.lab("auditstandards", "B")
    require(base["count"] == 7 and base["tileMode"] and base["path"] == path, "Not standard B")
    ops = Operations(test.cad, path)
    catalog = ops.read("catalog")["result"]
    test.log("catalog", catalog)
    require(not catalog["truncated"] and "Continuous" in catalog["linetypes"], "Incomplete styles")
    for i, (h, scale) in enumerate(((2.5, 50), (3.5, 25)), 1):
        name = f"M2_DIM_0{i}"
        style = f"M2_TX_0{i}"
        actual, = [r for r in catalog["dimension_details"] if r["name"] == name]
        native, = [r for r in base["dimStyles"] if r["name"] == name]
        require(style in catalog["text_styles"] and actual["text_style"] == native["textStyle"] == style and
                actual["scale"] == native["scale"] == scale and actual["text_height"] == native["textHeight"] == h,
                f"Style mismatch {name}")
    layers = {r["name"]: r for r in ops.read("get_layers")["result"]["layers"]}
    test.log("layers", layers)
    require(len(layers) == len(base["layers"]), "Layer count")
    for layer in base["layers"]:
        require(all(layers[layer["name"]][key] == layer[key] for key in
                    ("name", "handle", "locked", "frozen", "off", "current", "hidden", "dependent", "plottable")),
                "Layer mismatch")
    rows = {}
    offset = 0
    while True:
        page = ops.read("query_entities", dict(offset=offset, limit=2, summary=True, include_extents=True))["result"]
        test.log("page", page)
        require(page["count"] == 7 and page["scanned"] == 7, "Count mismatch")
        for entity in page["entities"]:
            require(entity["handle"] not in rows, "Repeated handle")
            rows[entity["handle"]] = entity
        offset = page["next_offset"]
        if offset is None:
            break
    require(len(rows) == len(base["entities"]), "Paging mismatch")
    for original in base["entities"]:
        row = rows[original["handle"]]
        require(row["layer"] == original["layer"], "Unexpected layer")
        for k, value in original["feature"].items():
            key = {"style": "dim_style" if row["type"] == "AlignedDimension" else "text_style",
                   "dimLinePoint": "dim_line_point", "scale": "dim_scale", "factor": "dim_lfac"}.get(k, k)
            if key in ("textHeight",):
                continue
            require(row.get(key) == value, f"Field mismatch {row['handle']} {key}")
    dim, = [r for r in rows.values() if r["type"] == "AlignedDimension"]
    require(dim["text"] == "复核 <> mm" and dim["measurement"] == 5000, "Overridden label and measurement")
    multi, = [r for r in rows.values() if r["type"] == "MText"]
    require(multi["text"].replace("\r", "") == "第一行\n第二行", "MText content")

    def reject(method, payload, code):
        try:
            ops.validate(method, payload)
        except GcadError as e:
            test.log("rejected", {"method": method, "reply": e.response})
            require(e.response["code"] == code and e.response["committed"] is False, "Unexpected refusal")
        else:
            raise RuntimeError(f"Unsafe preflight: {code}")

    for flag in ("locked", "frozen", "off"):
        name = "M2_" + flag.upper()
        layer = layers[name]
        require(layer[flag], "Expected protection missing")
        target, = [r for r in rows.values() if r["layer"] == name]
        reject("update_entities_batch", {"updates": [dict(handle=target["handle"], etag=target["etag"],
                                                           set={"color_index": 3})]}, "PROTECTED_LAYER")
        reject("update_layers_batch", {"layer_updates": [dict(name=name, handle=layer["handle"], before=layer,
                                                                set={"color_index": 1})]}, "PROTECTED_LAYER")
    reject("create_layers_batch", {"new_layers": [{"name": "m2_locked"}]}, "LAYER_EXISTS")
    require(test.lab("auditstandards", "B") == base, "Preflights changed B")
    request = make_request("preview", target=t, coordinates=UNITS, window=[-500, -1000, 5500, 3500])
    test.log("preview_request", request)
    response = test.cad.send(request, timeout=90)
    test.log("preview", response)
    after = test.cad.current(path)["active"]
    test.log("after_plot", after)
    require(test.lab("auditstandards", "B") == base and state["dbmod"] == after["dbmod"] == 0
            and state["target"] == after["target"], "Preview changed the clean fixture")
    require(response["ok"] and not response["saved"] and response["committed"] is False
            and Path(response["data"]["path"]).read_bytes()[:8] == b"\x89PNG\r\n\x1a\n",
            "Expected native PNG")
    empty = test.cad.send(make_request("preview", target=t, coordinates=UNITS,
                                       window=[90000, 90000, 91000, 91000]), timeout=90)
    test.log("empty_preview", empty)
    require(empty["code"] == "EMPTY_PREVIEW" and not empty["ok"] and empty["committed"] is False
            and test.lab("auditstandards", "B") == base and test.cad.current(path)["active"] == after,
            "Failed preview changed source or returned a blank image")
    print("Pristine preview passed; layers, styles, entities and DBMOD unchanged")


def layout(test):
    path = test.path("C")
    s = test.cad.current(path)
    test.log("state", s)
    a = s["active"]
    t = a["target"]
    native = test.lab("auditlayout", "C")
    require(native["insunits"] == a["insunits"] == 0 and a["unit"] == "unknown" and not a["writeEnabled"],
            "Undefined units were not protected")
    space = a["layout"]
    require(native["path"] == path and native["layout"] == space and native["count"] == 1, "Wrong C")
    require((t["space"] == "model") == native["tileMode"], "Model and layout disagree")
    params = dict(document_id=t["documentId"], space="Model" if native["tileMode"] else space,
                  if_revision=a["revision"], fields=["handle", "type", "layer"], limit=50)
    reply = test.cad.send(make_request("read", target=t, method="query_entities", args=params))
    test.log("read", reply)
    if native["tileMode"] or native["cvport"] == 1:
        data = reply["data"]["result"]
        expected_count = 1 if native["tileMode"] else native["paperCount"]
        require(reply["ok"] and data["count"] == expected_count and data["space"] == params["space"],
                "Wrong space read")
    else:
        require(reply["code"] == "WRONG_SPACE", "Viewport should not be accepted")
    # Only a preflight, never an apply. Check the native guard independently of the SDK.
    command = make_request("validate", target=t, coordinates=UNITS,
                           operations=[dict(id="denied", op="line", layer="0", start=[1, 2, 0], end=[2, 3, 0])])
    pipe = Pipe(test.cad.endpoint)
    try:
        rejection = json.loads(pipe.exchange(json.dumps(command).encode(), 12))
    finally:
        pipe.close()
    test.log("rejected", rejection)
    require(rejection["code"] == ("UNIT_MISMATCH" if native["tileMode"] else "WRONG_SPACE")
            and rejection["committed"] is False and not rejection["saved"], "Unsafe C preflight")
    require(test.lab("auditlayout", "C") == native, "C state changed")
    print(t["space"], space, a["unit"], rejection["code"])


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=("standards", "layout"))
    args = ap.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Run name")
    file = ROOT / "reports/runs" / f"styles-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf8") as out:
        test = Case(args.run, args.pid, args.session, out)
        with test.cad:
            (standards if args.case == "standards" else layout)(test)
            test.log("pass", args.case)
    print("PASS", args.case)
