"""M3.5. Run each case on its own empty controlled A. Never save or erase."""

import argparse
from hashlib import sha256
import importlib.util
import json
from pathlib import Path
import re
import sys
import sysconfig
import tempfile
from uuid import uuid4

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from boundaries3 import check, require, TEMPLATE

require(sys.flags.isolated and sys.flags.no_site and importlib.util.find_spec("win32com") is None, "Use -I -S -B")
sys.path.append(sysconfig.get_path("platlib"))
try:
    from openpyxl import Workbook
    from gcad_engineering.linked import clamp_revision, partition, relocate
    from gcad_engineering.pages import review_pages
    from gcad_engineering.register import SurveyMap, reconcile_register, register_edits, grid
finally:
    sys.path.pop()
from gcad_engineering.session import Drawing
from gcadai import Client


def digest(path):
    require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Redirected file")
    return sha256(path.read_bytes()).hexdigest()


def rect(x, y, w, h):
    return dict(type="Polyline", layer="0", closed=True,
                vertices=[[x, y, 0], [x+w, y, 0], [x+w, y+h, 0], [x, y+h, 0]])


def label(x, y, text):
    return dict(type="Text", layer="0", height=3, position=[x, y, 0], text=text)


def dimension(x, y, length):
    return dict(type="AlignedDimension", layer="0", start=[x, y, 0], end=[x+length, y, 0],
                dim_line_point=[x+length, y-12, 0], dim_style="ISO-25")


class Site:
    def __init__(self, cad, path, log):
        self.cad, self.path, self.log = cad, path, log
        self.target = cad.current(path)["active"]["target"]
        self.d = Drawing(cad, path)
        require(self.state()["dbmod"] == 0 and not self.model(), "Require a fresh A")

    def state(self):
        state = self.cad.current(self.path)
        a = state["active"]
        require(a["target"] == self.target and a["insunits"] == 4 and a["unit"] == "mm"
                and self.target["space"] == "model" and a["cmdActive"] == 0 and not a["isReadOnly"]
                and a["writeEnabled"] and a["tableWriteEnabled"] and len(state["documents"]) == 1
                and not state["blocked"] and not state["pendingWriteId"] and digest(self.path).upper() == TEMPLATE,
                "Unexpected document, endpoint or disk change")
        return a

    def model(self):
        return {r["handle"]: r for r in self.d.entities()}

    def read(self, handle):
        data = self.d.result("read_table", handle=handle)
        self.log("read_table", data)
        return data

    def submit(self, method, params, *, guard=None):
        initial, before = self.state(), self.model()
        plan = self.d.validate(method, params)
        self.log("preview", plan)
        require(plan["preview"]["dry_run"] and not plan["preview"]["committed"]
                and self.state() == initial and self.model() == before, "Preflight changed A")
        if guard:
            guard()
        ref = uuid4().hex
        self.log("request", dict(requestId=ref, method=method, params=params))
        response = self.d.apply(plan["validationId"], request_id=ref)
        self.log("reply", response)
        require(response["ok"] and response["committed"] and not response["saved"] and response["data"]["verified"],
                f"Check {ref}, do not replay")
        self.d = self.d.refreshed()
        after = self.model()
        handles = response["data"]["receipt"]["handles"]
        changed = {h for h in set(before) | set(after) if before.get(h) != after.get(h)}
        require(changed == (set() if method == "create_block" else set(handles)), "Unexpected set of changed handles")
        self.log("changes", dict(originals=[before[h] for h in changed if h in before],
                                 current=[after[h] for h in changed], unaffected=len(before.keys() - changed)))
        self.undo_point = ref, before
        return handles

    def create(self, items, **options):
        handles = self.submit("create_entities_batch", dict(entities=list(items.values()), **options))
        rows = self.model()
        return {name: rows[h] for name, h in zip(items, handles, strict=True)}

    def table(self, x, y, cells, widths):
        handle, = self.submit("create_table", dict(layer="0", position=[x, y, 0], cells=cells,
                                                  row_heights=[14] * len(cells), column_widths=widths))
        table = self.read(handle)
        require([c["text"] for c in table["cells"]] == sum(cells, []), "Table creation mismatch")
        return table

    def image(self, window):
        before = self.model()
        result = self.cad.call("preview", target=self.target, window=window,
                               coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"))
        require(Path(result["path"]).read_bytes().startswith(b"\x89PNG"), "Missing native preview")
        self.log("preview_png", result)
        self.d = self.d.refreshed()
        require(self.model() == before, "Plot changed source model")

    def undo(self):
        ref, rows = self.undo_point
        self.state()
        reply = self.cad.call("undo", target=self.target, referenceId=ref)
        self.d = self.d.refreshed()
        require(reply["verified"] and self.model() == rows, "U did not restore the input snapshot")
        self.log("undo", reply)


def verify_cells(original, after, edits):
    expected = {(e["row"], e["column"]): e["after"] for e in edits}
    for a, b in zip(original["cells"], after["cells"], strict=True):
        require(b == dict(a, text=expected.get((a["row"], a["column"]), a["text"])), "Unexpected cell formatting or value")


def new_book(path):
    # A synthetic, project-owned input. Never open an existing workbook for writing.
    data = Workbook()
    data.active.title = "North"
    data.create_sheet("South")
    for ws in data:
        ws.append(["N", "ID", "Pile", "E"])
        ws.append([2000, "ID-01", "PC", 1000])
    for i in (2, 3, 3, 5, 6, 7, 8):
        data["South"].append([2000, f"ID-{i:02d}", None if i == 8 else "PC", 1000.425 if i == 5 else 1000+(i-1)/10])
    tempfile.tempdir = str(path.parent)
    with path.open("xb") as output:
        data.save(output)
    data.close()


def ledger(s, book):
    new_book(book)
    signature = digest(book)
    origin = [-100, 0, 0]
    source = s.create(dict(seed=dict(type="Line", layer="0", start=origin, end=[-90, 0, 0])))["seed"]
    attrs = [dict(tag="ID", position=[-100, 4, 0], height=2.5, layer="0", text_style="Standard", default="ID-00")]
    s.submit("create_block", dict(name="M35_TX", base_point=origin, attributes=attrs,
                                  targets=[dict(handle=source["handle"], etag=source["etag"])]))
    items = dict(north=rect(-40, -40, 80, 80), south=rect(-5, -45, 800, 90),
                 box=rect(94, -5, 22, 10), cable=dict(type="Line", layer="0", start=[100, 0, 0], end=[100, -70, 0]))
    for i, x in enumerate([0, 100, 200, 300, 400, 500, 600, 700, 600.005], 1):
        key = f"ID-{i:02d}"
        items[key] = dict(type="BlockReference", name="M35_TX", layer="0", position=[x, 0, 0], attributes=dict(ID=key))
        items["T"+key] = label(x, -10, key)
    model = s.create(items)
    rows = [["ID", "North", "East", "Pile"]] + [
        [f"ID-{i:02d}", "2000", f"{1000+(i-1)/10:g}", "OLD" if i == 1 else "PC"] for i in (1, 2, 3, 4, 5, 7, 8)]
    table = s.table(10, -90, rows, [50, 45, 55, 35])
    handle = table["handle"]
    frame = SurveyMap("yx", "m", 4, (1000, 2000), (0, 0, 0))
    mapping = dict(id=0, first=1, second=2, pile=3)
    report = reconcile_register(table, [r for k, r in model.items() if k.startswith("ID-")],
                                [r for k, r in model.items() if k.startswith("TID-")],
                                dict(A=model["north"], B=model["south"]), book, book_map=frame, table_map=frame,
                                sheets=dict(North="A", South="B"), shared={"ID-01": ["A", "B"]},
                                book_columns=dict(id="B", first="A", second="D", pile="C"), table_columns=mapping,
                                first_row=2, cad_rows=range(1, len(rows)), id_tag="ID", boundary="include", tolerance=.01)
    s.log("T05", report)
    records = {r["id"]: r for r in report["records"]}
    check(records["ID-01"], dict(owners=["A", "B"], issues=["pile_mismatch"]))
    for i, issue in enumerate(("duplicate_workbook", "missing_workbook", "offset", "missing_cad", "nearby", "blank_pile"), 3):
        require(issue in records[f"ID-{i:02d}"]["issues"], f"Missed {issue}")
    try:
        register_edits(report, workbook=book, selected_rows=[3])
    except ValueError as exc:
        s.log("rejected", str(exc))
    else:
        raise RuntimeError("Duplicate ID silently selected")
    payload = register_edits(report, workbook=book, selected_rows=[1])
    s.submit("update_table", payload, guard=lambda: require(digest(book) == signature, "Workbook changed"))
    verify_cells(table, s.read(handle), payload["edits"])
    s.undo()
    require(s.read(handle) == table and digest(book) == signature, "T05 changed input")
    args = dict(frame=frame, row=2, columns=dict(id=0, first=1, second=2), id_tag="ID",
                destination=[2000.003, 1000.115], tolerance=.01)
    device = model["ID-02"]
    try:
        SurveyMap("", "m", 4, (1000, 2000), (0, 0, 0))
    except ValueError as exc:
        s.log("P05.ambiguous_axes", str(exc))
    else:
        raise RuntimeError("Unspecified survey axes accepted")
    move = relocate(device, model["box"], model["TID-02"], [(model["cable"], "start")],
                    table, s.model()[handle], **args)
    s.log("P05", move)
    check(move["delta"], [15, 3, 0])
    s.submit("update_entities_batch", dict(updates=move["updates"]))
    current = s.model()
    block = current[device["handle"]]
    check(block["position"], [115, 3, 0])
    check(block["attributes"], [dict(tag="ID", text="ID-02", position=[115, 7, 0])])
    check(current[model["box"]["handle"]]["vertices"], rect(109, -2, 22, 10)["vertices"])
    check(current[model["TID-02"]["handle"]], dict(position=[115, -7, 0], text="ID-02"))
    check(current[model["cable"]["handle"]], dict(start=[115, 3, 0], end=[100, -70, 0]))
    revised = s.read(handle)
    verify_cells(table, revised, move["updates"][-1]["set"]["cells"])
    check([grid(revised)[2, i] for i in (1, 2)], ["2000.003", "1000.115"])
    s.undo()
    require(s.read(handle) == table and digest(book) == signature, "P05 source restoration")
    s.log("unchanged_book", signature)


def pages(s):
    items = dict(left=rect(0, 0, 240, 175), right=rect(270, 0, 240, 175),
                 detail=label(170, 12, "M3-01"), summary=label(440, 12, "M3-02"),
                 dim=dimension(20, 142, 80), note=label(20, 108, "Cut lengths govern"))
    refs = {k: v["handle"] for k, v in s.create(items).items()}
    detail = s.table(20, 92, [["Part", "Cut", "Sketch", "Qty"], ["A1", "100", "80", "3"]], [45, 40, 50, 40])
    total = s.table(295, 110, [["Part", "Total (mm)"], ["A1", "240"]], [62, 85])
    report = review_pages(s.d, frames=[refs["left"], refs["right"]], titles=[refs["detail"], refs["summary"]],
                          details=[dict(table=detail["handle"], row=1, dimension=refs["dim"], note=refs["note"],
                                        expected_note="Cut lengths govern")], summary=[dict(table=total["handle"], row=1)],
                          detail_columns=dict(id=0, cut=1, sketch=2, quantity=3), total_columns=dict(id=0, total=1),
                          unit="mm", tolerance=1e-6)
    s.log("T06", report)
    check(report["issues"], [dict(page="M3-02", table=total["handle"], row=1, column=1,
                                  kind="subtotal", expected=300, actual=240)])
    check(report["checks"], [dict(page="M3-01", cut=100, quantity=3, measured=80, sketch=80, amount=300)])
    for page in report["pages"].values():
        s.image(page["window"])

def clamps(s):
    items = {}
    for name, x, w, t in (("K1", 0, 40, 4), ("K2", 175, 60, 6)):
        items[name+"section"] = rect(x, -50, w, t)
        items[name+"arc"] = dict(type="Arc", layer="0", center=[x+(90 if name == "K1" else 110), -70, 0],
                                 radius=30+t, start_angle=0, end_angle=180)
        items[name+"dim"] = dimension(x, -50, w)
    rows = s.create(items)
    columns = dict(id=0, width=1, thickness=2, quantity=3, length=4, mass=5, subtotal=6)
    specs = [["ID", "W", "T", "Qty", "Length", "kg", "Subtotal"],
             ["K1", "40", "4", "2", "200.531", "0.252", "0.504"], ["K2", "60", "6", "3", "203.673", "0.576", "1.727"]]
    table = s.table(0, -95, specs, [34, 30, 30, 36, 54, 44, 52])
    handle = table["handle"]
    plan = clamp_revision(rows["K1section"], rows["K1arc"], rows["K1dim"], table, s.model()[handle],
                          row=1, columns=columns, key="K1", width=50, thickness=5, tolerance=1e-6,
                          current=dict(width=40, thickness=4, radius=30, legs=50, density=7850, quantity=2, decimals=3))
    s.log("P02", plan)
    check(plan["after"], dict(quantity="2", length="202.102", mass="0.397", subtotal="0.793"))
    s.submit("update_entities_batch", dict(updates=plan["updates"]))
    actual = s.model()
    dim = actual[rows["K1dim"]["handle"]]
    check(dim, dict(start=[0, -50, 0], end=[50, -50, 0], measurement=50, dim_lfac=1))
    require(dim["text"] in ("", "<>", None), "Literal dimension override")
    check(actual[rows["K1section"]["handle"]], dict(vertices=rect(0, -50, 50, 5)["vertices"], area=250))
    check(actual[rows["K1arc"]["handle"]], dict(radius=35, center=[90, -70, 0]))
    for name, prior in rows.items():
        if name.startswith("K2"):
            require(actual[prior["handle"]] == prior, "Other clamp changed")
    revised = s.read(handle)
    verify_cells(table, revised, plan["updates"][-1]["set"]["cells"])
    values = grid(revised)
    expected = ["K1", "50", "5", "2", "202.102", "0.397", "0.793"]
    check([values[1, i] for i in range(7)], expected)
    s.log("P02.errors", {k: float(values[1, i]) - float(expected[i]) for k, i in columns.items() if i}
          | dict(measurement=dim["measurement"]-50))
    if s.visual:
        s.image([-8, -147, 335, -25])
    else:
        s.undo()
        require(s.read(handle) == table, "P02 restore failed")


def parcels(s):
    src = s.create(dict(a=rect(550000, 0, 20000, 20000), b=rect(565000, 10000, 20000, 20000),
                        cut=rect(554000, 4000, 4000, 4000)))
    layers = dict(only_a="M35_A", only_b="M35_B", both="M35_AB")
    report = partition(src["a"], src["b"], holes_a=[src["cut"]], holes_b=[], layers=layers,
                       unit="mm", area_unit="m2", tolerance=1e-7, area_tolerance=1e-6, text_height=600, decimals=1)
    s.log("P09", report)
    check(report, dict(unit="m2", a=384, b=400, overlap=50, total=734))
    check(report["pieces"], [dict(zone="only_a", holes=1, area=334), dict(zone="only_b", holes=0, area=350),
                             dict(zone="both", holes=0, area=50)])
    items = {f"{p['zone']}.{i}": e for p in report["pieces"] for i, e in enumerate(p["entities"])}
    out = s.create(items, new_layers=[dict(name=name, color_index=i)
                                     for name, i in zip(layers.values(), [1, 5, 7], strict=True)])
    for name, spec in items.items():
        expected = dict(spec)
        if expected.get("alignment") == "MiddleCenter":
            expected["alignment_point"] = expected.pop("position")
        check(out[name], expected, name)
    nets = {}
    for piece in report["pieces"]:
        zone = piece["zone"]
        rows = [row for name, row in out.items() if name.startswith(zone+".")]
        *loops, text = rows
        require(all(loop["closed"] for loop in loops) and all(row["layer"] == layers[zone] for row in rows),
                "Open loop or incorrect layer")
        nets[zone] = (loops[0]["area"] - sum(loop["area"] for loop in loops[1:])) / 1_000_000
        check(text["text"], f"{nets[zone]:.1f} m2")
    check(nets, dict(only_a=334, only_b=350, both=50))
    check(sum(nets.values()), 734)
    s.log("native_areas", nets)
    if s.visual:
        s.image([547000, -3000, 588000, 33000])
    else:
        s.undo()


def run(args, stream):
    def log(stage, data):
        print(json.dumps(dict(stage=stage, data=data), ensure_ascii=False, allow_nan=False), file=stream, flush=True)

    base = ROOT / "sandbox/m2" / args.run
    path = base / "A/同名测试.dwg"
    start = json.loads((base / "start.json").read_text(encoding="utf8"))
    ready = json.loads((base / "lab/ready.json").read_text(encoding="utf8"))
    plugin = base / "lab/GcadAI.Plugin.dll"
    require(base.resolve(strict=True) == base and start["run"] == args.run and start["controlled"] is True
            and args.pid == start["pid"] == ready["pid"] and start["start"] == str(ready["startTicks"])
            and Path(start["drawing"]) == path and digest(path).upper() == TEMPLATE
            and Path(start["plugin"]) == plugin and start["sha"] == digest(plugin).upper()
            and start["version"].startswith("0.3.0-m3.") and importlib.util.find_spec("win32com") is None
            and "win32com" not in sys.modules, "Incorrect instance, fixture or dependencies")
    client, = (base / "clients").glob("*/gcadai.exe")
    require(client.resolve(strict=True) == client, "Redirected client")
    log("baseline", dict(start=start, drawing=TEMPLATE))
    with Client.connect(pid=args.pid, session_id=args.session, timeout=65) as cad:
        cap = cad.call("capabilities")
        log("capabilities", cap)
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["sandboxOnly"]
                and not cap["autoSave"] and not cap["testPaths"] and Path(cap["clientDirectory"]) == client.parent
                and cad.current(path)["pluginVersion"] == start["version"] and "create_table" in cap["methods"]
                and (args.case != "ledger" or "create_block" in cap["methods"]), "Unexpected endpoint")
        site = Site(cad, path, log)
        site.visual = args.visual
        if args.case == "ledger":
            ledger(site, Path(stream.name).with_suffix(".xlsx"))
            workflows = ["T05", "P05"]
        else:
            pages(site)
            clamps(site)
            parcels(site)
            workflows = ["T06", "P02", "P09"]
        log("pass", dict(workflows=workflows, visual=args.visual, final=site.state(), disk=digest(path)))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("--case", choices=("ledger", "pages"), required=True)
    parser.add_argument("--visual", action="store_true", help="Separate plot pass without invalidating undo checks")
    args = parser.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,61}", args.run), "Expected M3 Lab")
    report = ROOT / "reports/runs" / f"engineering3-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf-8") as stream:
        try:
            run(args, stream)
        except Exception as exc:
            print(json.dumps(dict(stage="failed", message=str(exc)), ensure_ascii=False), file=stream)
            raise
    print("PASS", args.case)
