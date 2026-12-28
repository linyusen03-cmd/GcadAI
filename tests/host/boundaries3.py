"""M3.3 Q03 / E04 / E05. One fresh controlled A, no saving, closing or erasing.

Use python -I -S -B -X utf8 boundaries3.py --run m3... --pid ... --session ...
"""

import argparse
from hashlib import sha256
import importlib.util
import json
import math
from pathlib import Path
import re
import subprocess
import sys
import sysconfig
import time
from uuid import uuid4

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
TEMPLATE = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"
STYLE = dict(layer="M3_BOUNDARY", color_index=3, linetype="Continuous", linetype_scale=1.5, lineweight=25)
PARAMS = dict(unit="mm", tolerance=1e-7)


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def check(actual, expected, key="value"):
    if isinstance(expected, dict):
        for k, v in expected.items():
            check(actual[k], v, f"{key}.{k}")
    elif isinstance(expected, list):
        require(len(actual) == len(expected), f"{key}: length differs")
        for i, v in enumerate(expected):
            check(actual[i], v, f"{key}[{i}]")
    elif type(expected) in (int, float):
        require(type(actual) in (int, float) and math.isclose(actual, expected, rel_tol=0, abs_tol=PARAMS["tolerance"]),
                f"{key}: {actual} vs {expected}")
    else:
        require(type(actual) is type(expected) and actual == expected, f"{key}: {actual} vs {expected}")


def fixtures():
    def line(x1, y1, x2, y2):
        return dict(type="Line", start=[x1, y1, 0], end=[x2, y2, 0], **STYLE)

    def poly(pts, bulges=None, closed=True):
        return dict(type="Polyline", vertices=[[*p, 0] for p in pts], bulges=bulges or [0] * len(pts),
                    closed=closed, elevation=0, **STYLE)

    def rect(x, y, w, h):
        return poly([(x, y), (x + w, y), (x + w, y + h), (x, y + h)])

    return dict(left=rect(0, 100, 10, 10), right=rect(10, 100, 10, 10), same=rect(0, 100, 10, 10),
                lap=rect(5, 105, 10, 10), side=line(10, 100, 10, 110), short=line(9.999, 105, 10.001, 105),
                along=line(2, 100, 5, 100), near=line(10.001, 101, 10.001, 104),
                tri1=poly([(0, 0), (10, 0), (0, 10)]), tri2=poly([(10, 10), (4, 10), (10, 4)]),
                bent=poly([(42, 102), (48, 103), (48, 110), (45, 111)], [0, .5, 0, 0], False),
                neck=poly([(30, 0), (40, 0), (40, 4), (50, 4), (50, 0), (60, 0), (60, 10), (50, 10),
                           (50, 6), (40, 6), (40, 10), (30, 10)]),
                oval=poly([(80, 0), (100, 0), (100, 10), (80, 10)], [0, 1, 0, 1]),
                outer=rect(100, 100, 20, 20), hole=rect(106, 106, 8, 8),
                pass_through=line(98, 110, 122, 110), in_hole=rect(108, 108, 2, 2),
                e0=line(140, 100, 150, 100), e1=line(150, 100, 150, 110), e2=line(150, 110, 140, 110),
                e3=line(140, 110, 140, 100), duplicate=line(150, 100, 140, 100))


def proposals(b, src, log):
    def pair(a, other, expected, *, boundary="include", clearance=0, holes=()):
        result = b.audit(src[a], src[other], boundary=boundary, clearance=clearance, holes=holes, **PARAMS)
        log("Q03." + a + "." + other, result)
        check(result, dict(a=src[a]["handle"], b=src[other]["handle"], **expected))
        check(math.dist(*result["closest"]), result["distance"])

    pair("left", "same", dict(relation="coincident", distance=0, overlap_area=100))
    pair("left", "right", dict(relation="touch", distance=0, shared_edge_length=10, overlap_area=0))
    pair("lap", "left", dict(relation="overlap", overlap_area=25, outside_area=75, assigned=False))
    pair("short", "left", dict(relation="crossing", outside_length=.001, distance=0))
    pair("near", "side", dict(distance=.001, collision=True), clearance=.001)
    pair("near", "side", dict(distance=.001, collision=False), clearance=.0005)
    pair("along", "left", dict(assigned=True, boundary_contact=True))
    pair("along", "left", dict(assigned=False, boundary_contact=True), boundary="exclude")
    pair("tri1", "tri2", dict(relation="outside", distance=math.sqrt(8), intersects=False))
    pair("in_hole", "outer", dict(assigned=True, boundary_distance=8))
    pair("in_hole", "outer", dict(assigned=False, distance=2), holes=[src["hole"]])

    def reject(name, fn):
        try:
            fn()
        except ValueError as exc:
            log("refused." + name, str(exc))
        else:
            raise RuntimeError("Unexpected proposal: " + name)

    axis = dict(start=[40, 100, 0], end=[40, 120, 0])
    mirrored = b.mirror(src["bent"], **axis, **PARAMS)
    check(mirrored, dict(vertices=[[38, 102, 0], [32, 103, 0], [32, 110, 0], [35, 111, 0]],
                         bulges=[0, -.5, 0, 0], closed=False))
    log("E04.mirror", dict(axis=axis, source=src["bent"]["handle"], output=mirrored))
    neck = b.offset(src["neck"], direction="inward", distance=2, **PARAMS)
    log("E04.multi", neck)
    require(neck["multiple"] and len(neck["candidates"]) == 2, "Expected two offsets")
    check([p["area"] for p in neck["candidates"]], [36, 36])
    reject("ambiguous", lambda: b.select_offset(neck))
    reject("collapse", lambda: b.offset(src["neck"], direction="inward", distance=6, **PARAMS))
    reject("arc_collapse", lambda: b.offset(src["oval"], direction="inward", distance=5, **PARAMS))
    oval = b.offset(src["oval"], direction="inward", distance=2, **PARAMS)
    log("E04.arc", oval)
    check(oval["candidates"], [dict(area=120 + 9 * math.pi)])
    arc, = b.select_offset(oval)
    check(arc, dict(vertices=[[80, 2, 0], [100, 2, 0], [100, 8, 0], [80, 8, 0]], bulges=[0, 1, 0, 1]))
    # This fixture explicitly selects the right-hand island, never a default first part.
    island, = b.select_offset(neck, index=1)
    require({tuple(v[:2]) for v in island["vertices"]} >= {(52, 2), (58, 2), (58, 8), (52, 8)},
            "Wrong offset island")
    joined, = b.rebuild([src["left"], src["right"]], **PARAMS)
    annulus, = b.rebuild([src["outer"]], holes=[src["hole"]], **PARAMS)
    network = [src[k] for k in ("e0", "e1", "e2", "e3", "duplicate")]
    fixed, = b.rebuild(network, **PARAMS)
    reject("open_network", lambda: b.rebuild(network[:3], **PARAMS))
    reject("invalid_hole", lambda: b.rebuild([src["outer"]], holes=[src["left"]], **PARAMS))
    check([joined, annulus, fixed], [dict(area=200, hole_count=0), dict(area=336, hole_count=1),
                                    dict(area=100, hole_count=0)])
    parts = b.clip(src["pass_through"], src["outer"], holes=[src["hole"]], **PARAMS)
    parts.sort(key=lambda p: p["start"])
    check(parts, [dict(start=[100, 110, 0], end=[106, 110, 0]), dict(start=[114, 110, 0], end=[120, 110, 0])])
    log("E05", dict(joined=joined, annulus=annulus, network=fixed, clipped=parts))
    exterior, interior = annulus["entities"]
    return dict(mirror=mirrored, offset=island, arc=arc, joined=joined["entities"][0],
                exterior=exterior, interior=interior, fixed=fixed["entities"][0], clip0=parts[0], clip1=parts[1])


def verify_results(rows, src):
    check(rows["mirror"]["length"], src["bent"]["length"])
    for name, area, perimeter in (("offset", 36, 24), ("arc", 120 + 9 * math.pi, 40 + 6 * math.pi),
                                  ("joined", 200, 60), ("exterior", 400, 80), ("interior", 64, 32),
                                  ("fixed", 100, 40)):
        row = rows[name]
        check(row, dict(closed=True, area=area, length=perimeter, **STYLE), name)
        vertices = [tuple(p) for p in row["vertices"]]
        require(len(vertices) == len(set(vertices)), "Repeated endpoint " + name)
    check(rows["exterior"]["area"] - rows["interior"]["area"], 336)
    check([rows[k]["length"] for k in ("clip0", "clip1")], [6, 6])


def exercise(args, stream):
    def log(stage, data):
        stream.write(json.dumps(dict(stage=stage, time=time.time(), data=data), ensure_ascii=False, allow_nan=False) + "\n")
        stream.flush()

    def digest(path):
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Redirected fixture or binary")
        return sha256(path.read_bytes()).hexdigest().upper()

    base = ROOT / "sandbox/m2" / args.run
    path = base / "A/同名测试.dwg"
    start = json.loads((base / "start.json").read_text(encoding="utf8"))
    ready = json.loads((base / "lab/ready.json").read_text(encoding="utf8"))
    require(base.resolve(strict=True) == base and start["run"] == args.run and start["controlled"] is True
            and args.pid == start["pid"] == ready["pid"] and start["start"] == str(ready["startTicks"])
            and Path(start["drawing"]) == path and digest(path) == TEMPLATE
            and Path(start["plugin"]) == base / "lab/GcadAI.Plugin.dll" and start["sha"] == digest(Path(start["plugin"]))
            and start["version"].startswith("0.3.0-m3."), "Unexpected Lab binary, process or A drawing")
    client, = (base / "clients").glob("*/gcadai.exe")
    require(client.resolve(strict=True) == client, "Redirected runtime")
    require(sys.flags.isolated and sys.flags.no_site and importlib.util.find_spec("win32com") is None,
            "Run with -I -S -B. No alternate CAD interface is permitted")
    sys.path.append(sysconfig.get_path("platlib"))
    try:
        import shapely
        from shapely.ops import nearest_points
    finally:
        sys.path.pop()
    sys.path.insert(0, str(ROOT / "src/gcadai-python"))
    from gcadai import Client
    from gcad_engineering import boundaries
    from gcad_engineering.session import Drawing
    require(importlib.util.find_spec("win32com") is None and "win32com" not in sys.modules, "Non-isolated imports")
    log("baseline", dict(start=start, drawing=TEMPLATE, shapely=shapely.__version__, geometry=digest(Path(boundaries.__file__))))

    class Recorded(Client):
        def send(self, request, **options):
            record = request["action"] in ("validate", "apply", "undo")
            if record:
                log("request", request)
            reply = super().send(request, **options)
            if record or not reply["ok"]:
                log("reply", reply)
            return reply

    with Recorded.connect(pid=args.pid, session_id=args.session, timeout=60) as cad:
        cap = cad.call("capabilities")
        log("capabilities", cap)
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["sandboxOnly"] and not cap["autoSave"]
                and cap["protocol"] == 2 and not cap["testPaths"] and Path(cap["clientDirectory"]) == client.parent
                and "create_entities_batch" in cap["methods"], "Wrong endpoint")
        initial = cad.current(path)
        log("initial", initial)
        target = initial["active"]["target"]

        def state():
            status = cad.current(path)
            active = status["active"]
            require(active["target"] == target and target["space"] == "model" and active["insunits"] == 4
                    and active["unit"] == PARAMS["unit"] and active["writeEnabled"] and not active["isReadOnly"]
                    and active["cmdActive"] == 0 and active["documentCount"] == len(status["documents"]) == 1
                    and not status["blocked"] and not status["pendingWriteId"] and status["pluginVersion"] == start["version"]
                    and digest(path) == TEMPLATE, "Changed A binding or disk file")
            return active

        def model(drawing):
            return {item["handle"]: item for item in drawing.entities()}

        def independent(rows):
            proc = subprocess.run([sys.executable, "-I", "-S", "-B", "-X", "utf8",
                                   str(ROOT / "tests/GcadAI.Lab/lab.py"), args.run, "status"],
                                  capture_output=True, encoding="utf8", timeout=25, check=True)
            native = json.loads(proc.stdout)["result"]["model"]
            log("lab", native)
            require(native["path"] == str(path) and not native["readOnly"] and len(rows) == native["count"]
                    and set(rows) == {r["handle"] for r in native["entities"]}, "Independent model mismatch")
            for entity in native["entities"]:
                check(rows[entity["handle"]], dict(layer=entity["layer"], type=entity["type"], **(entity["feature"] or {})))

        def submit(drawing, before, items, setup=False):
            active = state()
            require(model(drawing) == before, "Source changed")
            payload = dict(entities=list(items.values()))
            if setup:
                payload["new_layers"] = [dict(name=STYLE["layer"], color_index=4)]
            plan = drawing.validate("create_entities_batch", payload)
            preview = plan["preview"]
            require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == len(items)
                    and model(drawing) == before and state() == active, "Unexpected preview or side effects")
            rid = uuid4().hex
            reply = drawing.apply(plan["validationId"], request_id=rid)
            require(reply["ok"] and reply["committed"] and not reply["saved"] and reply["data"]["verified"],
                    "Commit failed, do not replay")
            after = model(drawing.refreshed())
            handles = reply["data"]["receipt"]["handles"]
            require(len(after) == len(before) + len(items) and set(after) - set(before) == set(handles)
                    and all(after[h] == r for h, r in before.items()), "Original objects changed")
            named = {name: after[h] for name, h in zip(items, handles, strict=True)}
            log("sources" if setup else "results", named)
            for name, expected in items.items():
                check(named[name], expected, name)
            independent(after)
            return rid, named, after

        drawing = Drawing(cad, path)
        require(state()["dbmod"] == 0 and model(drawing) == {}, "Require an untouched blank A")
        independent({})
        _, src, baseline = submit(drawing, {}, fixtures(), setup=True)
        drawing = drawing.refreshed()
        hit = drawing.result("query_entities", analysis=dict(op="intersect", a=src["side"]["handle"], b=src["short"]["handle"]))
        log("native_intersection", hit)
        check(hit["points"], [[10, 105, 0]])
        items = proposals(boundaries, src, log)
        ref, result, _ = submit(drawing, baseline, items)
        verify_results(result, src)
        restored = cad.call("undo", target=target, referenceId=ref)
        require(restored["verified"] and model(drawing.refreshed()) == baseline, "Source model not restored by one U")
        independent(baseline)
        log("pass", dict(workflows=["Q03", "E04", "E05"], restored=restored, final=state(), disk=digest(path)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    args = parser.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,61}", args.run), "Expected an M3 Lab run")
    report = ROOT / "reports/runs" / f"boundaries3-{args.run}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf8") as output:
        exercise(args, output)
    print("PASS Q03 E04 E05")
