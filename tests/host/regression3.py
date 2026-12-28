"""M3 regression slices, one pristine controlled A per case. No switch, erase or save."""

import argparse
from hashlib import sha256
import importlib.util
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
TEMPLATE = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"
CASES = ("basic", "sheet", "pickfirst", "engineering", "rack", "blocks", "recovery", "curves")


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def digest(path):
    require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Redirected input")
    return sha256(path.read_bytes()).hexdigest().upper()


def exercise(args, stream):
    require(sys.flags.isolated and sys.flags.no_site and sys.flags.dont_write_bytecode
            and all(importlib.util.find_spec(x) is None for x in ("win32com", "pythoncom", "comtypes")), "Use -I -S -B")
    base = ROOT / "sandbox/m2" / args.run
    path = base / "A/同名测试.dwg"
    start = json.loads((base / "start.json").read_text("utf8"))
    ready = json.loads((base / "lab/ready.json").read_text("utf8"))
    plugin = base / "lab/GcadAI.Plugin.dll"
    require(base.resolve(strict=True) == base and start["run"] == args.run and start["controlled"] is True
            and args.pid == start["pid"] == ready["pid"] and start["start"] == str(ready["startTicks"])
            and Path(start["drawing"]) == path and digest(path) == TEMPLATE and Path(start["plugin"]) == plugin
            and digest(plugin) == start["sha"] and start["version"].startswith("0.3.0-m3."), "Not the designated Lab")
    executable, = (base / "clients").glob("*/gcadai.exe")
    require(executable.resolve(strict=True) == executable, "Redirected client")
    runtime = executable.parent / "src/gcadai-python"
    sys.path[:0] = [str(runtime), str(ROOT / "tests/host"), str(ROOT / "examples/python"),
                    str(Path(__file__).resolve().parent)]
    from gcadai import Client
    from gcadai.operations import Operations
    from gcad_engineering.session import Drawing
    from controlled import Controlled
    for module in ("gcadai", "gcad_engineering"):
        require(Path(sys.modules[module].__file__).resolve().is_relative_to(runtime), "Use the embedded SDK")

    passed = []
    def log(stage, value):
        print(json.dumps({"stage": stage, "data": value}, ensure_ascii=False, allow_nan=False), file=stream, flush=True)

    class Run(Controlled):
        def check(self, fresh=False):
            state = self.cad.current(str(path))
            a = state["active"]
            require(state["pluginVersion"] == start["version"] and a["target"] == target and target["space"] == "model"
                    and a["documentCount"] == len(state["documents"]) == 1 and not a["isReadOnly"] and a["writeEnabled"]
                    and a["insunits"] == 4 and a["unit"] == "mm" and a["cmdActive"] == 0
                    and not state["blocked"] and not state["pendingWriteId"] and not state["dispatchStalled"]
                    and digest(path) == TEMPLATE, "Changed A binding, unit or disk file")
            if fresh:
                require(a["dbmod"] == 0 and self.count() == 0, "Require a new blank A")
            return a

        def step(self, name, ids, fn):
            log("case_begin", dict(name=name, ids=ids, state=self.check()))
            print("START", name, ids, flush=True)
            fn()
            result = dict(name=name, ids=ids, state=self.check())
            log("case_pass", result)
            passed.append(dict(name=name, ids=ids))

        def command(self, *args):
            raise RuntimeError("No drawing switches permitted")

        def lab(self, action, alias=None):
            require((action == "status" and alias is None) or alias == "A" and action in {
                "inspectselection", "pickfirst", "clearfirst", "abort", "externaladd", "externaledit",
                "externalundo", "externalredo", "externalstatus"}, "Unexpected Lab operation")
            return super().lab(action, alias)

    log("identity", dict(case=args.case, binary=start["sha"], version=start["version"],
                         run=args.run, pid=args.pid, template=TEMPLATE))
    site = Run(args, stream)
    with site.cad as cad:
        target = cad.current(str(path))["active"]["target"]
        require(Path(cad.call("capabilities")["clientDirectory"]) == executable.parent, "Wrong runtime")
        site.check(fresh=True)
        site.expect("A", empty=True)
        if args.case == "basic":
            site.step("protected", ["S01", "S02", "S07"], site.protected)
            site.step("abort", ["S07"], site.abort)
            site.step("replay", ["S07"], site.write_undo)
            site.step("layers", ["S03", "E02"], site.layers)
            site.step("shapes", ["S05", "D01", "Q02"], site.shapes)
            site.step("circles", ["S06", "S07", "D01"], site.circles)
            site.step("transforms", ["E01"], site.transforms)
        elif args.case == "pickfirst":
            site.step("preselection", ["S04", "Q04", "O01"], site.selections)
        elif args.case == "sheet":
            from sheet import Sheet, WINDOW, verify_sheet

            class LayoutTest(Sheet):
                def __init__(self):
                    self.run, self.pid, self.session, self.out = args.run, args.pid, args.session, stream
                    self.cad, self.base, self.alias, self.target = cad, base, "A", target
                    self.allowed = {str(path)}
                    self.before = {}

                def bind(self):
                    self.initial = self.state(True)["active"]
                    self.ops = Operations(cad, path)
                    require(self.snapshot() == self.before, "Expected original nine objects or initial blank")

                def preview(self):
                    def environment():
                        a = self.state()["active"]
                        return dict(scope={k: a[k] for k in ("target", "layout", "unit", "ucs", "backgroundPlot")},
                                    selection=self.query("get_selection", fields=["handle"])["entities"],
                                    layers=self.query("get_layers"))
                    before = environment()
                    result = cad.call("preview", target=target, coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                                      window=WINDOW)
                    png = Path(result["path"])
                    require(png.resolve(strict=True).parent == executable.parent / "sandbox/previews"
                            and png.read_bytes().startswith(b"\x89PNG") and png.stat().st_size == result["bytes"]
                            and result["window"] == WINDOW and environment() == before and self.snapshot() == self.before,
                            "Unverified native preview")
                    log("png", dict(**result, digest=digest(png)))

            sheet = LayoutTest()
            sheet.bind()
            site.step("sheet_create", ["D01", "D02", "D03", "Q01", "Q02"], lambda: sheet.write(False))
            sheet.before = sheet.snapshot()
            verify_sheet(sheet.named(sheet.before), False)
            site.step("sheet_csv", ["Q04"], lambda: sheet.export(Path(stream.name).with_suffix(".csv")))
            sheet.bind()
            site.step("sheet_edit_undo", ["D02", "D03", "E01"], lambda: sheet.write(True))
            sheet.bind()
            site.step("sheet_visual", ["D02", "D03", "O01"], lambda: sheet.write(True, preview_edited=True))
        elif args.case == "engineering":
            from engineering_cases import Engineering, BOOK, BOOK_SHA, seed_items, match, ownership
            from exchange import specs, extract, render
            from tray_revision import revision

            class Field(Engineering):
                def __init__(self):
                    self.run, self.pid, self.session, self.out = args.run, args.pid, args.session, stream
                    self.cad, self.base, self.alias, self.target = cad, base, "A", target
                    self.allowed = {str(path)}
                    self.roles = None

                def log(self, stage, value):
                    if stage == "baseline":
                        self.roles = value["roles"]
                    log(stage, value)

                def bind(self):
                    self.ops = Drawing(cad, path)
                    self.initial = self.state(True)["active"]
                    self.before = self.snapshot()
                    if self.roles is None:
                        require(not self.before, "Expected blank A")
                    else:
                        self.items = {key: self.before[h] for key, h in self.roles.items()}
                        require(set(self.before) == set(self.roles.values())
                                and all(match(spec, self.items[k]) for k, spec in seed_items().items()), "Seed changed")

            field = Field()
            require(digest(BOOK).lower() == BOOK_SHA, "Unexpected demo workbook")
            def exchange():
                field.bind()
                items = specs()
                plan = field.ops.validate("create_entities_batch", dict(entities=items))
                def verify(receipt):
                    rows = field.snapshot()
                    require(set(receipt["handles"]) == set(rows) and all(
                        match(spec, rows[h]) for h, spec in zip(receipt["handles"], items, strict=True)), "Export seed")
                    records = extract(list(rows.values()))
                    log("exchange_rows", records)
                    data = render(records)
                    file = Path(stream.name).with_suffix(".csv")
                    with file.open("xb") as output:
                        output.write(data)
                    require(file.read_bytes() == data, "Exchange file mismatch")
                    log("csv", dict(path=str(file), sha256=digest(file)))
                field.execute("exchange", plan, len(items), verify)
            site.step("two_racks_csv", ["P10"], exchange)
            for name, ids in [("piles", ["T04", "P10"]), ("vertices", ["T07"]), ("tray", ["P07", "P08"]),
                              ("seed", ["P03", "P06"]), ("strings", ["P03"]), ("zones", ["P06"]),
                              ("colors", ["P08"]), ("cables", ["P04"])]:
                field.bind()
                fn = field.changes_case if field.roles else field.create
                site.step(name, ids, lambda: fn(name))
            def branch_revision():
                field.bind()
                changes = revision(field.items["branch"])
                patches = [dict(handle=field.items[k]["handle"], etag=field.items[k]["etag"], set=v)
                           for k, v in changes.items()]
                plan = field.ops.validate("update_entities_batch", dict(updates=patches))
                def verify(receipt):
                    rows = field.snapshot()
                    require(rows.keys() == field.before.keys() and
                            {h for h in rows if rows[h] != field.before[h]} == set(receipt["handles"]) ==
                            {p["handle"] for p in patches}, "Unexpected tray update")
                    values = {k: rows[h] for k, h in field.roles.items()}
                    require(all(match(p, values[k]) for k, p in changes.items()), "Branch geometry")
                    log("tray_revision", dict(changes=changes, ownership=ownership(values)))
                field.execute("branch_revision", plan, 3, verify)
            site.step("branch_revision", ["P07", "P08"], branch_revision)
            require(digest(BOOK).lower() == BOOK_SHA, "Changed workbook")
        elif args.case == "rack":
            from parameters import Case

            class FrameTest(Case):
                def __init__(self):
                    self.cad, self.path, self.log, self.target = cad, str(path), log, target

            site.step("group_5000_6000", ["P01", "D03"], lambda: FrameTest().run("roundtrip"))
        else:
            from regression_cases import blocks, recovery, curves
            {"blocks": blocks, "recovery": recovery, "curves": curves}[args.case](site)
        log("pass", dict(case=args.case, completed=passed, disk=digest(path), final=site.check()))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--case", choices=CASES, required=True)
    options = parser.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,46}", options.run), "Only controlled m3 runs")
    output = ROOT / "reports/runs" / f"p0-{options.run}-{options.case}-{uuid4().hex}.jsonl"
    print(output, flush=True)
    with output.open("x", encoding="utf8") as stream:
        try:
            exercise(options, stream)
        except Exception as exc:
            print(json.dumps(dict(stage="failed", message=str(exc)), ensure_ascii=False), file=stream, flush=True)
            raise
    print("PASS", options.case, flush=True)
