"""O02. Requires an authenticated Lab A and a controlled endpoint, never starts CAD."""
import argparse
from collections import Counter
import json
from math import dist
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from dimension_probe import DimensionCase, ROOT, Operations, require
from blocks3 import BLANK, digest
from gcadai import GcadError


def check_dxf(path, selected, point, unit):
    """Independent group-code check for this controlled R2007 text DXF sample."""
    entities = []
    section, inside = False, False
    with path.open(encoding="utf-8-sig") as stream:
        for key, value in zip(stream, stream, strict=True):
            key, value = int(key), value.rstrip("\r\n")
            if key == 0:
                if value == "ENDSEC":
                    inside = False
                elif inside:
                    entities.append({0: [value]})
                section = value == "SECTION"
            elif section and key == 2:
                inside, section = value == "ENTITIES", False
            elif inside and entities:
                entities[-1].setdefault(key, []).append(value)
    expected = ["ARC", "TEXT", "INSERT", "LEADER"] + ([] if selected else ["LINE", "CIRCLE"])
    require(Counter(item[0][0] for item in entities) == Counter(expected), "Unexpected DXF entity set")
    lookup = {item[0][0]: item for item in entities}

    def xy(kind, expected, index=0, code=10):
        actual = [float(lookup[kind][c][index]) for c in (code, code+10)]
        require(dist(actual, expected[:2]) < 1e-7, "Wrong DXF point for " + kind)

    xy("ARC", point(-35, 0))
    require(abs(float(lookup["ARC"][40][0]) - 10*unit) < 1e-7
            and abs(float(lookup["ARC"][50][0])) < 1e-7
            and abs(float(lookup["ARC"][51][0]) - 90) < 1e-7, "Arc data")
    xy("TEXT", point(-40, 20))
    require(lookup["TEXT"][1] == ["材料表 M3"], "Chinese text not preserved")
    xy("INSERT", point(10, 0))
    require(lookup["INSERT"][2] == ["M3_VECTOR"], "Wrong block")
    for i, pos in enumerate([(20, -10), (30, 0), (50, 0)]):
        xy("LEADER", point(*pos), i)
    if not selected:
        xy("CIRCLE", point(60, 30))
        xy("LINE", point(-60, -30))
        xy("LINE", point(-56, -25), code=11)
    return expected


def run(case, fmt, lab_wmf, arm_wmf, cn_style):
    path = Path(case.path("A"))
    cad = case.cad
    cap = cad.call("capabilities")
    method = "export_" + fmt
    require(cap["controlledWrite"] and (lab_wmf or method in cap["approvalMethods"]) and digest(path) == BLANK,
            "Need controlled export and blank fixture")
    require(case.check_target()["dbmod"] == 0 and case.lab("status")["model"]["count"] == 0, "Need clean A")
    observation = case.lab("vectoraudit", "A")
    if lab_wmf or arm_wmf:
        require(fmt == "wmf" and (case.base / "lab/wmf.local").is_file() and observation["filedia"] in (0, 1),
                "Need the dedicated WMF test grant")
        if arm_wmf:
            require(observation["filedia"] == 1, "Use the ordinary path when dialogs are already disabled")
    elif fmt == "wmf":
        require(observation["filedia"] == 0, "FILEDIA is enabled, refusing interactive export")
    style = "Standard"
    if cn_style:
        require(lab_wmf or arm_wmf, "Dedicated WMF trial required")
        created = case.lab("wmffont", "A")
        style = created["style"]
        require(style == "M3_WMF_CN" and created["CharacterSet"] == 134, "Chinese font not available")
    view = case.lab("inspectselection", "A")["view"]
    unit = int(min(view["width"]/180, view["height"]/100))
    require(unit >= 1 and not view["perspective"] and abs(view["twist"]) < 1e-9, "Need a plan view")
    x0, y0 = [round(a+b) for a, b in zip(view["center"], view["target"])]
    point = lambda x, y: [x0+unit*x, y0+unit*y, 0]

    def scene():
        page = Operations(cad, path).read("query_entities")["result"]
        require(page["next_offset"] is None, "Incomplete scene")
        return {item["handle"]: item for item in page["entities"]}

    def submit(action, values, *, output=None, request_id=None):
        exporting = output is not None
        before, state = scene(), case.check_target()
        ops = Operations(cad, path)
        plan = ops.validate(action, values)
        case.log("preview", plan)
        preview = plan["preview"]
        require(preview["dry_run"] and not preview["committed"] and scene() == before
                and state == case.check_target(), "Preview changed source")
        approval = None
        if exporting:
            require(not output.exists() and not output.is_symlink() and preview["destination"] == str(output)
                    and preview["scope"] == values["scope"] and preview["source"] == str(path)
                    and preview["handles"] == [item["handle"] for item in values["targets"]]
                    and plan["approvalRequired"], "Unexpected file or selection")
            approval = dict(decision="approve_once", expectedPath=str(path), method=method,
                            validationId=plan["validationId"], previewDigest=plan["previewDigest"])
        ref = request_id or uuid4().hex
        case.log("pending", {"request": ref, "operation": action, "values": values, "approval": approval})

        def verify(reply):
            r = reply["data"]["receipt"]
            case.log("receipt", reply)
            require(reply["committed"] and reply["data"]["verified"] and digest(path) == BLANK, "Commit mismatch")
            if not exporting:
                after = scene()
                require(not reply["saved"] and all(after[k] == v for k, v in before.items()), "Unrelated edits")
                return
            require(r["destination"] == str(output) and not r["source_saved"] and r["sha256"] == digest(output)
                    and r["affected_count"] == len(values["targets"]) and scene() == before
                    and r["dbmod_before"] == r["dbmod_after"] == state["dbmod"], "Source or export changed")
            if fmt == "dxf":
                case.log("group-check", check_dxf(output, values["scope"] == "selection", point, unit))
            else:
                from wmf_records import inventory
                records = inventory(output.read_bytes())
                case.log("wmf", records)
                require(records["vectors"] and sum(records["vectors"].values()) == r["records"]["vector"],
                        "No confirmed vector output")
                require([item["value"] for item in records["strings"]] == ["材料表 M3"], "WMF text loss")

        reply = ops.apply(plan["validationId"], request_id=ref, verify=verify, approval=approval)
        require(reply["ok"] and reply["requestId"] == ref, str(reply))
        return reply["data"]["receipt"]

    def create(items):
        return submit("create_entities_batch", {"entities": [dict(item, layer="0") for item in items]})["handles"]

    def targets(keys):
        rows = scene()
        return [dict(handle=h, etag=rows[h]["etag"]) for h in keys]

    items = create([dict(type="Line", start=point(-60, -30), end=point(-56, -25)),
                    dict(type="Circle", center=point(60, 30), radius=unit*5)])
    submit("create_block", dict(name="M3_VECTOR", targets=targets(items[:1]), base_point=point(-60, -30)))
    subset = create([
        dict(type="Arc", center=point(-35, 0), radius=unit*10, start_angle=0, end_angle=90),
        dict(type="Text", text_style=style, position=point(-40, 20), text="材料表 M3", height=unit*4),
        dict(type="BlockReference", name="M3_VECTOR", position=point(10, 0)),
        dict(type="Leader", arrow=True,
             vertices=[point(20, -10), point(30, 0), point(50, 0)])])
    case.log("source_scene", scene())
    for scope, chosen in [("selection", subset), ("model", items + subset)]:
        output = case.base / f"O02-{scope}.{fmt}"
        if lab_wmf:
            from wmf_records import inventory
            before = scene()
            previous = case.check_target()
            require(not output.exists() and not output.is_symlink(), "WMF already exists")
            stage = 1 if scope == "selection" else 2
            require(case.lab("wmf" + scope, "A")["requested"] == stage, "Unexpected WMF stage")
            deadline = time.monotonic() + 10
            while True:
                receipt = case.lab("wmfstatus", "A")
                if not receipt["running"]:
                    break
                require(time.monotonic() < deadline, "Unknown WMF status, inspect original request")
                time.sleep(.15)
            observed = receipt["evidence"]
            require(receipt["filedia"] == observation["filedia"] and not receipt["error"]
                    and receipt["stage"] == stage, str(receipt))
            require(observed["before"] == observed["after"] == observation["filedia"] and observed["during"] == 0
                    and set(observed["handles"]) == set(chosen) and observed["output"] == str(output)
                    and observed["sha256"] == digest(output) and previous["dbmod"] == receipt["dbmod"]
                    and digest(path) == BLANK and before == scene(), "WMF output or source mismatch")
            records = inventory(output.read_bytes())
            case.log("wmf_records", records)
            require(records["vectors"], "No vector records")
            require([item["value"] for item in records["strings"]] == ["材料表 M3"], "WMF text loss")
            continue
        fields = dict(destination=str(output), scope=scope, targets=targets(chosen))
        if arm_wmf:
            rid = uuid4().hex
            grant = dict(requestId=rid, session=cad.endpoint.session_id, method=method, scope=scope, handles=chosen)
            marker = case.base / "lab" / f"wmf-{scope}.request.json"
            require(marker.parent.resolve(strict=True) == marker.parent and not output.exists(), "Unexpected trial path")
            with marker.open("x", encoding="utf-8") as stream:
                json.dump(grant, stream)
            try:
                armed = case.lab("wmfarm", "A")
                require(armed["before"] == 1 and armed["during"] == 0 and armed["requestId"] == rid
                        and armed["scope"] == scope, "Temporary setting not verified")
                submit(method, fields, output=output, request_id=rid)
            finally:
                restored = case.lab("wmfrestore", "A")
                require(restored["requestId"] == rid and restored["filedia"] == observation["filedia"],
                        "FILEDIA restoration unknown")
            require(restored["complete"], str(restored))
        else:
            submit(method, fields, output=output)
        try:
            Operations(cad, path).validate(method, fields)
        except GcadError as exc:
            require(exc.response["code"] == "OUTPUT_EXISTS", str(exc))
            case.log("denied", exc.response)
        else:
            raise RuntimeError("Overwrite was allowed")
    require(case.lab("vectoraudit", "A")["filedia"] == observation["filedia"], "FILEDIA changed")
    case.log("pass", {"format": fmt, "scope": ["selection", "model"], "lab_wmf": lab_wmf, "arm_wmf": arm_wmf})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--format", choices=("dxf", "wmf"), default="dxf")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--lab-wmf", action="store_true")
    modes.add_argument("--arm-wmf", action="store_true")
    parser.add_argument("--cn-style", action="store_true")
    args = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Invalid run")
    log = ROOT / "reports/runs" / f"vector-{args.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as stream:
        test = DimensionCase(args, stream)
        with test.cad:
            try:
                run(test, args.format, args.lab_wmf, args.arm_wmf, args.cn_style)
            except Exception as exc:
                test.log("stop", getattr(exc, "response", str(exc)))
                raise
