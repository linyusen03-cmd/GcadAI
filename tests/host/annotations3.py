"""D04 / D06 / D07. Disposable, empty M3 Lab A only. Never save, switch or close."""

import argparse
from copy import deepcopy
from hashlib import sha256
import json
import math
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai import Client, GcadError, make_request
from gcadai.operations import Operations

DIGEST = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"
CASES = ("d04", "d06", "branches", "shapes", "hatch")
WINDOWS = {"d04": [-22, 60, 145, 110], "d06": [-10, 15, 125, 62], "branches": [115, 15, 195, 62],
           "shapes": [-20, -42, 60, 8], "hatch": [65, -42, 198, 8]}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def check(actual, expected, field="object"):
    if isinstance(expected, dict):
        for k, v in expected.items():
            check(actual[k], v, field + "." + k)
    elif isinstance(expected, list):
        require(len(actual) == len(expected), f"{field}: unexpected length")
        for i, v in enumerate(expected):
            check(actual[i], v, f"{field}[{i}]")
    elif type(expected) in (float, int):
        require(type(actual) in (float, int) and math.isclose(actual, expected, abs_tol=1e-6, rel_tol=1e-10),
                f"{field}: {actual} vs {expected}")
    else:
        require(actual == expected and type(expected) == type(actual), f"{field}: {actual} vs {expected}")


def specs(cases):
    result = {}
    if "d04" in cases:
        origin = [94, 72, 0]
        slope = [94 + 20 * math.sqrt(3), 92, 0]
        result.update(
            hole_r=dict(type="Circle", center=[0, 82, 0], radius=10),
            hole_d=dict(type="Circle", center=[52, 82, 0], radius=10),
            reference=dict(type="Line", start=origin, end=[134, 72, 0]),
            slope=dict(type="Line", start=origin, end=slope),
            radius=dict(type="RadialDimension", center=[0, 82, 0], chord=[6, 90, 0],
                        dim_style="ISO-25", leader_length=8),
            diameter=dict(type="DiametricDimension", chord=[62, 82, 0], far_chord=[42, 82, 0],
                          dim_style="ISO-25", leader_length=8),
            angle=dict(type="Point3AngularDimension", center=origin, start=[134, 72, 0],
                       end=slope, arc_point=[123, 80, 0], dim_style="ISO-25"))
    if "d06" in cases:
        result.update(
            leader=dict(type="Leader", arrow=True, dim_style="ISO-25", dim_scale=1,
                        vertices=[[0, 25, 0], [20, 43, 0], [35, 43, 0]]),
            note=dict(type="Text", position=[21, 44, 0], text="L-01", height=3),
            multi=dict(type="MLeader", vertices=[[55, 24, 0], [68, 38, 0], [85, 44, 0]],
                       text="ML-01", height=3))
    if "branches" in cases:
        result["two"] = dict(type="MLeader", text="ML-02", height=3, branches=[
            [[125, 22, 0], [140, 30, 0], [158, 40, 0]],
            [[125, 55, 0], [140, 49, 0], [158, 40, 0]]])
    if "shapes" in cases:
        result.update(
            ellipse=dict(type="Ellipse", center=[5, -15, 0], major_axis=[12, 9, 0], ratio=0.5),
            weld=dict(type="Solid", vertices=[[30, -24, 0], [48, -24, 0], [30, -9, 0]]))
    if "hatch" in cases:
        result.update(
            closed=dict(type="Polyline", closed=True, vertices=[
                [75, -30, 0], [105, -30, 0], [105, -5, 0], [75, -5, 0]]),
            inside=dict(type="Circle", center=[90, -17, 0], radius=4),
            outer=dict(type="Circle", center=[135, -17, 0], radius=12),
            open=dict(type="Polyline", closed=False, vertices=[[160, -30, 0], [184, -30, 0], [184, -5, 0]]))
    return {name: dict(layer="0", **spec) for name, spec in result.items()}


def verify_initial(rows, items):
    for name, item in items.items():
        actual = rows[name]
        expected = item.copy()
        if name in ("radius", "diameter", "angle"):
            expected.pop("leader_length", None)
            expected.pop("arc_point", None)
            expected["measurement"] = {"radius": 10, "diameter": 20, "angle": 30}[name]
            require(actual["text"] in ("", "<>"), "Dimension has literal override")
            if name != "angle":
                expected["dim_lfac"] = 1
        elif name == "ellipse":
            expected.pop("ratio")
            expected.update(minor_axis=[-4.5, 6, 0], closed=True)
        elif name == "multi":
            vertices = expected.pop("vertices")
            expected.update(leader_lines=1, text_position=vertices[-1])
            check(actual["vertices"][:2], vertices[:2], "MLeader arrow and bend")
        elif name == "two":
            lines = expected.pop("branches")
            expected.update(leader_lines=2, text_position=lines[0][-1])
            branches = sorted(actual["branches"], key=lambda b: b["vertices"][0][1])
            require(len(branches) == len({x["line_index"] for x in branches}) == 2, "Branch identities")
            for branch, line in zip(branches, lines):
                check(branch["vertices"][:2], line[:2], "branch arrow and bend")
        check(actual, expected, name)


def exercise(args, stream):
    folder = ROOT / "sandbox/m2" / args.run
    path = folder / "A/同名测试.dwg"
    ready = folder / "lab/ready.json"
    require(ready.resolve(strict=True) == ready and json.loads(ready.read_text(encoding="utf-8"))["pid"] == args.pid,
            "Wrong Lab process")

    def disk():
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1
                and sha256(path.read_bytes()).hexdigest().upper() == DIGEST, "Wrong or changed A drawing")

    def log(stage, value):
        stream.write(json.dumps(dict(stage=stage, data=value), ensure_ascii=False, allow_nan=False) + "\n")
        stream.flush()

    class Recorded(Client):
        def send(self, request, **options):
            if request["action"] in ("validate", "apply", "preview", "undo"):
                log("request", request)
            result = super().send(request, **options)
            if request["action"] in ("validate", "apply", "preview", "undo") or not result["ok"]:
                log("reply", result)
            return result

    disk()
    with Recorded.connect(pid=args.pid, session_id=args.session, timeout=60) as cad:
        cap = cad.call("capabilities")
        log("capabilities", cap)
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["sandboxOnly"]
                and not cap["testPaths"] and not cap["autoSave"] and cap["protocol"] == 2, "Wrong endpoint")
        start = cad.current(path)
        log("initial", start)
        target = start["active"]["target"]

        def state():
            s = cad.current(path)
            a = s["active"]
            require(a["target"] == target and a["unit"] == "mm" and a["insunits"] == 4
                    and a["documentCount"] == len(s["documents"]) == 1 and a["writeEnabled"]
                    and target["space"] == "model" and not a["cmdActive"] and not a["isReadOnly"]
                    and not s["blocked"] and not s["pendingWriteId"], "Lost Lab A binding")
            return s

        def rows():
            page = Operations(cad, path).read("query_entities")["result"]
            require(page["next_offset"] is None and page["document_id"] == target["documentId"], "Incomplete read")
            return {r["handle"]: r for r in page["entities"]}

        require(state()["active"]["dbmod"] == 0 and not rows(), "A must be an untouched blank")

        def denied(method, payload, code):
            old, before = rows(), state()["active"]
            try:
                Operations(cad, path).validate(method, payload)
            except GcadError as exc:
                require(exc.response["code"] == code, str(exc))
            else:
                raise RuntimeError("Unexpected validation success")
            require(rows() == old and state()["active"] == before, "Rejection changed A")

        current = {}

        def submit(items, inspect, *, update=False, undo=False):
            nonlocal current
            before, active = rows(), state()["active"]
            require(before == current, "Baseline changed")
            method = "update_entities_batch" if update else "create_entities_batch"
            payload = {"updates" if update else "entities": list(items.values())}
            op = Operations(cad, path)
            plan = op.validate(method, payload)
            preview = plan["preview"]
            require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == len(items)
                    and rows() == before and state()["active"] == active, "Validation changed A")
            ref = uuid4().hex
            assigned = {}

            def verify(reply):
                nonlocal current
                log("commit", reply)
                receipt = reply["data"]["receipt"]
                handles = receipt["handles"]
                require(reply["committed"] and not reply["saved"] and reply["data"]["verified"]
                        and receipt["document_id"] == target["documentId"] and receipt["plan_id"] == plan["validationId"]
                        and len(set(handles)) == len(handles) == len(items), "Invalid receipt")
                assigned.update(zip(items, handles))
                current = rows()
                log("readback", current)
                require((set(handles) <= before.keys() if update else set(handles).isdisjoint(before))
                        and current.keys() == before.keys() | set(handles)
                        and all(current[h] == v for h, v in before.items() if h not in handles), "Changed other objects")
                inspect({k: current[h] for k, h in assigned.items()})

            result = op.apply(plan["validationId"], request_id=ref, verify=verify)
            require(result["ok"] and not result.get("replayed") and state()["active"]["dbmod"] & 1, str(result))
            if undo:
                require(state()["undoableRequestId"] == ref, "Lost undo")

                def restored(reply):
                    nonlocal current
                    current = rows()
                    log("restored", current)
                    require(reply["data"]["undone"] and reply["data"]["verified"] and current == before,
                            "Undo did not restore exact baseline")

                answer = cad.send(make_request("undo", target=target, referenceId=ref), verify=restored)
                require(answer["ok"] and not answer.get("replayed"), "Undo failed")
            return assigned

        initial = specs(args.case)
        submit(initial, lambda r: verify_initial(r, initial), undo=True)
        if args.preview or set(args.case) & {"branches", "hatch"}:
            ids = submit(initial, lambda r: verify_initial(r, initial))

        def pin(name):
            h = ids[name]
            return dict(handle=h, etag=current[h]["etag"])

        if "branches" in args.case:
            original = current[ids["two"]]
            expected = deepcopy(original)
            expected.pop("etag")
            line = min(expected["branches"], key=lambda v: v["vertices"][0][1])
            end = [130, 19, 0]
            patch = dict(line_index=line["line_index"], before=line["vertices"][0], after=end)
            line["vertices"][0] = end
            wrong = dict(**pin("two"), set={"branch": dict(patch, before=[124, 22, 0])})
            denied("update_entities_batch", {"updates": [wrong]}, "STALE_BRANCH")
            edit = {"two": dict(**pin("two"), set={"branch": patch})}
            submit(edit, lambda r: check(r["two"], expected, "changed branch"), update=True, undo=True)
            if args.preview:
                submit(edit, lambda r: check(r["two"], expected, "changed branch"), update=True)

        if "hatch" in args.case:
            def hatch(name, **params):
                source = pin(name)
                return dict(type="Hatch", layer="0", boundary_handle=source["handle"],
                            boundary_etag=source["etag"], **params)

            denied("create_entities_batch", {"entities": [hatch("open", pattern="ANSI31")]}, "INVALID_PARAMS")
            hatches = dict(pattern=hatch("closed", pattern="ANSI31", holes=[pin("inside")],
                                        pattern_angle=20, pattern_scale=0.8),
                           fill=hatch("outer", pattern="SOLID"))

            def filled(result):
                check(result["pattern"], dict(type="Hatch", loops=2, pattern="ANSI31", pattern_angle=20,
                                              pattern_scale=0.8, area=750 - math.pi * 16, associative=False))
                check(result["fill"], dict(type="Hatch", loops=1, pattern="SOLID", area=144 * math.pi,
                                           associative=False))

            submit(hatches, filled, undo=True)
            if args.preview:
                submit(hatches, filled)

        if args.preview:
            windows = [WINDOWS[k] for k in args.case]
            window = [f(v[i] for v in windows) for i, f in enumerate((min, min, max, max))]
            env = state()["active"]
            view = cad.call("preview", timeout=120, target=target, window=window,
                            coordinates=dict(unit="mm", frame="WCS", angleUnit="deg"))
            png = Path(view["path"])
            after = state()["active"]
            require(png.resolve(strict=True) == png and png.suffix.lower() == ".png"
                    and png.stat().st_size == view["bytes"] and view["window"] == window
                    and png.read_bytes().startswith(bytes.fromhex("89504E470D0A1A0A"))
                    and all(env[k] == after[k] for k in ("target", "layout", "ucs", "backgroundPlot"))
                    and rows() == current, "Preview changed A or returned an invalid image")
            log("png", dict(view, sha256=sha256(png.read_bytes()).hexdigest()))
            print(png, flush=True)
        disk()
        require(rows() == current, "Final readback mismatch")
        log("pass", dict(cases=args.case, preview=args.preview, original=DIGEST, final=state()))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--pid", required=True, type=int)
    p.add_argument("--session", required=True)
    p.add_argument("--run", required=True)
    p.add_argument("--case", nargs="+", choices=CASES, default=CASES)
    p.add_argument("--preview", action="store_true")
    args = p.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", args.run), "Dedicated M3 Lab run required")
    file = ROOT / "reports/runs" / f"annotations3-{args.run}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf-8") as stream:
        exercise(args, stream)
    print("PASS", *args.case)


if __name__ == "__main__":
    main()
