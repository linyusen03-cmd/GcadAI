"""仅限已激活的合成实验图。每个场景单独调用，禁止自动打开、切图或保存。"""

import argparse
import json
import math
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
if sys.flags.no_site:
    sys.path.insert(0, str(ROOT / "tests/engineering"))
    from run_isolated import EngineeringLibraries, verify_client
    verify_client()
    sys.meta_path.append(EngineeringLibraries)
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from mdi import Case, require
from gcadai import make_request
from gcad_engineering.session import Drawing
from gcad_engineering.changes import preview_changes
from gcad_engineering.geometry import centers, number_vertices, station_points, support_ownership, vertex_csv
from gcad_engineering.ledger import read_ledger, reconcile
from gcad_engineering.piles import delivery, preview_piles, read_locations, reject_duplicates
from gcad_engineering.regions import Outline, RegionIndex
from gcad_engineering.workbooks import digest

if sys.flags.no_site:
    verify_client()


BOOK = ROOT / "examples/engineering/demo.xlsx"
BOOK_SHA = "4acec054b9ecb348bc9bd0d49e012207bc4864f28e804cde21ab88e4ff9a00ae"
MAPPING = dict(sheets=["桩位"], first_row=2, label_column="A", x_column="C", y_column="B",
               z_column="D", slope_deg_column="E", source_unit="m")
FIELDS = ["handle", "type", "layer", "color_index", "etag", "start", "end", "center", "radius",
          "vertices", "bulges", "closed", "text", "position", "height", "rotation", "text_style"]
BASED = ("strings", "zones", "colors", "cables")


def poly(points, *, closed=False, color=256):
    return dict(type="Polyline", layer="0", vertices=points, closed=closed,
                bulges=[0] * len(points), color_index=color)


def label(text, xyz, color=256):
    return dict(type="Text", layer="0", position=xyz, height=70, text=text,
                rotation=0, color_index=color, text_style="Standard")


def rectangle(left, right, bottom, top, color):
    return poly([[left, bottom, 0], [right, bottom, 0], [right, top, 0], [left, top, 0]],
                closed=True, color=color)


def match(expected, actual):
    if isinstance(expected, dict):
        return all(k in actual and match(v, actual[k]) for k, v in expected.items())
    if isinstance(expected, list):
        return len(expected) == len(actual) and all(match(a, b) for a, b in zip(expected, actual))
    if type(expected) in (int, float):
        return type(actual) in (int, float) and math.isclose(expected, actual, abs_tol=1e-7, rel_tol=0)
    return expected == actual


def vertex_items():
    lines = [poly([[170, 270, 0], [460, 830, 0], [1130, 970, 0]]),
             poly([[1560, 320, 120], [2540, 410, 120], [2080, 1600, 120]], closed=True)]
    _, texts = number_vertices([{**row, "handle": str(i)} for i, row in enumerate(lines, 1)],
                               layer="0", height=50, offset=[35, 45, 0], rotation_deg=90)
    return {**dict(zip(("open", "closed"), lines)),
            **{f"point{i}": {**t, "text_style": "Standard"} for i, t in enumerate(texts, 1)}}


def tray_items():
    main = poly([[0, 0, 100], [3000, 0, 100], [3000, 2000, 100], [5000, 2000, 100]])
    branch = poly([[3000, 1000, 100], [4500, 1000, 100]])
    stations = [1000, 2500, 3500, 4000, 5500, 6500]
    points = [p["position"] for p in station_points({**main, "handle": "1"}, stations)]
    points += [[4100, 1000, 100], [4100, 1000, 600]]
    rows = {"main": main, "branch": branch}
    for i, (x, y, z) in enumerate(points):
        rows[f"support{i}"] = dict(type="Circle", center=[x, y, z], radius=30, layer="0", color_index=256)
        if i == 7:
            continue  # 脱离路径的负例，不布置横担。
        dx, dy = (300, 0) if i in (2, 3) else (0, 300)
        rows[f"arm{i}"] = dict(type="Line", start=[x - dx, y - dy, z], end=[x + dx, y + dy, z], layer="0")
    return rows


def ownership(items):
    routes = [items["main"], items["branch"]]
    supports = [{**items[f"support{i}"], "anchor": items[f"support{i}"]["center"]} for i in range(8)]
    require(len({tuple(s["anchor"]) for s in supports}) == 8, "支架三维点重复")
    report = support_ownership(routes, supports, tolerance=0.01)
    require([r["status"] for r in report] == ["unique"] * 3 + ["conflict"] + ["unique"] * 3
            + ["disconnected"], "三通归属异常")
    require([r["routes"] for r in report] == [[routes[0]["handle"]]] * 3 +
            [[r["handle"] for r in routes]] + [[routes[0]["handle"]]] * 2 + [[routes[1]["handle"]], []],
            "支架归属路径不符")
    for i in range(7):
        arm = items[f"arm{i}"]
        middle = [(x + y) / 2 for x, y in zip(arm["start"], arm["end"])]
        require(match(600, math.dist(arm["start"], arm["end"])) and match(middle, supports[i]["anchor"]),
                "横担长度或中心异常")
    return report


def seed_items():
    return {
        **tray_items(),
        "west": rectangle(10000, 15000, 0, 4000, 2),
        "east": rectangle(15000, 20000, 0, 4000, 3),
        "short": rectangle(16500, 17500, 1200, 1500, 1),
        "long": rectangle(10500, 13000, 2200, 2500, 4),
        "locked": rectangle(10800, 12000, 3100, 3400, 5),
        "inv1": label("IV-001", [11700, 650, 0], 2),
        "inv2": label("IV-002", [18200, 650, 0], 3),
        "tag1": label("TX-001 2000kVA", [11000, 5200, 0]),
        "tag2": label("TX-002 2000kVA", [17100, 5200, 0]),
        "feed1": poly([[11000, 5000, 0], [11000, 4600, 0], [11700, 4600, 0]]),
        "feed2": poly([[17100, 5000, 0], [17100, 4600, 0], [18200, 4600, 0]]),
    }


def distribution(items):
    def outline(key, tag=None):
        return Outline.from_path({**items[key], "path": items[key]["handle"]}, label=tag)

    index = RegionIndex([("W", outline("west")), ("E", outline("east"))], area_tolerance=0.01)
    keys = ["short", "long", "locked"] + (["copy"] if "copy" in items else [])
    rows = [index.classify(outline(k, f"{i:03d}")) for i, k in enumerate(keys, 1)]
    require(all(not r["review"] for r in rows), "跨区或存在不确定外框")
    expected = ["E", "E", "W", "W"] if "copy" in items else ["E", "W", "W"]
    require([next(iter(r["regions"])) for r in rows] == expected, "组串分区不符")
    return rows


class Engineering(Case):
    def state(self, write=False):
        state = self.cad.current(self.path(self.alias))
        active = state["active"]
        require(active["target"] == self.target and active["unit"] == "mm" and active["insunits"] == 4
                and active["quiescent"] and active["editorQuiescent"] and active["cmdActive"] == 0
                and active["target"]["space"] == "model" and not active["isReadOnly"]
                and not state["blocked"] and not state["dispatchStalled"]
                and all(d["path"] in self.allowed and d["named"] for d in state["documents"]), "不安全的实验状态")
        if write:
            require(active["writeEnabled"] and active["undoRecording"] and not state["pendingWriteId"],
                    "未开放写入或存在未决回执")
        self.log("state", state)
        return state

    def snapshot(self):
        state = self.state()
        rows = self.ops.refreshed().entities(fields=FIELDS)
        values = {v["handle"]: v for v in rows}
        model = self.lab("status")["model"]
        require(model["path"] == self.path(self.alias) and model["dbmod"] == state["active"]["dbmod"]
                and model["count"] == len(values) and not model["readOnly"]
                and {v["handle"] for v in model["entities"]} == set(values), "实验接口与 SDK 对象清单不符")
        for item in model["entities"]:
            row = values[item["handle"]]
            require(row["layer"] == item["layer"] and match(item["feature"] or {}, row), "独立几何回读不符")
        self.log("snapshot", values)
        return values

    def begin(self, args):
        self.alias = args.alias
        self.cad.timeout = 90
        path = Path(self.path(self.alias))
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "测试图路径异常")
        self.allowed = set(self.cad.call("capabilities")["testPaths"])
        require(str(path) in self.allowed, "测试范围不含指定图")
        self.target = self.cad.current(str(path))["active"]["target"].copy()
        self.initial = self.state(True)["active"]
        self.ops = Drawing(self.cad, str(path))
        if self.alias == "E":
            return
        self.before = self.snapshot()
        if args.case in BASED:
            self.items = self.seed_snapshot(args.seed_log)
            return
        self.expect(self.alias, empty=self.alias == "A")
        require(len(self.before) == int(self.alias == "C"), "需要空 A 或仅含标记的 C")

    def seed_snapshot(self, logname):
        root = ROOT / "reports/runs"
        source = root / logname
        prefix = f"engineering-{self.run}-{self.alias}-seed-"
        require(source.resolve(strict=True).parent == root.resolve() and source.name == logname
                and re.fullmatch(re.escape(prefix) + r"[0-9a-f]{32}\.jsonl", logname), "仅接受本轮 seed 日志文件名")
        records = [json.loads(line) for line in source.read_text(encoding="utf-8").splitlines()]
        require(records[-1]["stage"] == "pass" and records[-1]["data"] == "seed", "seed 未通过")
        seed, = [row["data"] for row in records if row["stage"] == "baseline"]
        require(seed["target"] == self.target and seed["pid"] == self.pid and seed["snapshot"] == self.before,
                "基线目标已变化或对象不一致")
        specs = seed_items()
        refs = seed["roles"]
        require(set(refs) == set(specs) and len(set(refs.values())) == len(specs)
                and len(self.before) == len(specs) + int(self.alias == "C"), "基线清单异常")
        rows = {k: self.before[h] for k, h in refs.items()}
        require(all(match(spec, rows[k]) for k, spec in specs.items()), "基线几何与脚本预期不符")
        self.log("seed_source", {"file": logname, "sha256": digest(source)})
        return rows

    def execute(self, name, plan, count, verify, *, keep=False, restored=None):
        self.log("preview", plan)
        preview = plan["preview"]
        require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == count
                and plan["revision"] == self.initial["revision"], "预检范围或版本不符")
        current = self.state(True)["active"]
        require(all(current[k] == self.initial[k] for k in ("target", "revision", "dbmod")), "预检后基线变化")
        if self.alias != "E":
            require(self.snapshot() == self.before, "预检改变了对象")
        self.ops.assert_current()
        if name == "piles":
            require(digest(BOOK) == BOOK_SHA, "工作簿已变化")
        request_id = uuid4().hex
        self.log("pending", {"requestId": request_id, "target": self.target, "validationId": plan["validationId"]})

        def check(reply):
            self.log("commit", reply)
            data = reply["data"]
            receipt = data["receipt"]
            require(reply["committed"] and not reply["saved"] and data["verified"] and data["changed"]
                    and receipt["committed"] and receipt["document_id"] == self.target["documentId"]
                    and receipt["plan_id"] == plan["validationId"] and receipt["affected_count"] == count
                    and len(set(receipt["handles"])) == len(receipt["handles"]) == count, "业务回执异常")
            verify(receipt)

        reply = self.ops.apply(plan["validationId"], request_id=request_id, verify=check)
        self.log("confirmed", reply)
        require(reply["ok"] and not reply.get("replayed"), f"提交异常，按原编号核查 {request_id}")
        state = self.state(True)
        require(state["active"]["dbmod"] & 1 and state["undoableRequestId"] == request_id, "未取得本次撤销资格")
        if keep:
            require(name == "seed", "仅 seed 可保留试验基线")
            return
        undo = make_request("undo", target=self.target, referenceId=request_id)
        self.log("undo_request", undo)

        def undo_check(answer):
            self.log("undo", answer)
            data = answer["data"]
            require(data["undone"] and data["verified"] and data["referenceId"] == request_id, "U 归属异常")
            if restored:
                restored()
            else:
                require(self.snapshot() == self.before, "U 后原图元与基线不一致")

        result = self.cad.send(undo, verify=undo_check)
        self.log("undo_confirmed", result)
        require(result["ok"] and not result.get("replayed"), "U 未通过核验，请勿重试")
        self.state(True)

    def create(self, name):
        if name == "piles":
            require(digest(BOOK) == BOOK_SHA, "仅允许配套合成工作簿")
            blank_rows = []
            raw = read_locations(BOOK, drawing_insunits=4, blank_rows=blank_rows, **MAPPING)
            report = {**delivery(raw, drawing_insunits=4), "blank_rows": blank_rows}
            self.log("workbook", {"sha256": BOOK_SHA, "mapping": MAPPING, "delivery": report})
            require(report["duplicate_ids"] == {"001": ["桩位!2", "桩位!5"]}
                    and report["missing_slopes"] == ["桩位!4"] and blank_rows == ["桩位!3"]
                    and [(r.x, r.y, r.z, r.slope_deg) for r in raw] == [
                        (12875, -2250, 3500, -10), (13125, 17000, 3550, None), (13125, 18000, 4000, 10)],
                    "单位、标高、坡度或重复编号不符")
            try:
                reject_duplicates(raw + [raw[0]], 0)
            except ValueError as error:
                require("桩位!2" in str(error), "重复点来源行错误")
                self.log("rejected_duplicate", str(error))
            else:
                raise RuntimeError("未拦截重复点")
            ticket = preview_piles(self.ops, BOOK, layer="0", radius_m=0.12, tolerance=0.01, **MAPPING)
            require(list(ticket.rows) == raw and ticket.sha256 == BOOK_SHA, "桩位数据变化")
            specs = {str(r.row): dict(type="Circle", center=[r.x, r.y, r.z], radius=120, layer="0") for r in raw}
            plan = {"validationId": ticket.validation_id, "preview": ticket.preview, "revision": self.initial["revision"]}
        else:
            specs = {"vertices": vertex_items, "tray": tray_items, "seed": seed_items}[name]()
            plan = self.ops.validate("create_entities_batch", {"entities": list(specs.values())})
        self.log("expected", specs)

        def check(receipt):
            roles = dict(zip(specs, receipt["handles"], strict=True))
            after = self.snapshot()
            require(set(after) - set(self.before) == set(roles.values())
                    and all(after[h] == old for h, old in self.before.items()), "创建波及非目标对象")
            items = {k: after[h] for k, h in roles.items()}
            require(all(match(spec, items[k]) for k, spec in specs.items()), "图元位置、图层或原值不符")
            checks = [{"handle": roles[k], "expect": spec} for k, spec in specs.items()]
            verified = self.ops.refreshed().result("verify_entities", checks=checks, failures_only=True)
            self.log("verified", verified)
            require(verified["ok"] and verified["passed"] == len(specs) and not verified["results"], "独立回读异常")
            if name == "piles":
                points = centers(list(items.values()), tolerance=1e-8)
                require([[p["x"], p["y"], p["z"]] for p in points] == [x["center"] for x in specs.values()],
                        "圆心导出轴序异常")
                self.log("center_export", [dict(p, source=r.address) for p, r in zip(points, raw, strict=True)])
            elif name == "vertices":
                rows, texts = number_vertices([items["open"], items["closed"]], layer="0", height=50,
                                              offset=[35, 45, 0], rotation_deg=90)
                require([r["number"] for r in rows] == list(range(1, 7))
                        and [r["line"] for r in rows] == [1, 1, 1, 2, 2, 2]
                        and all(match(t, items[f"point{i}"]) for i, t in enumerate(texts, 1)), "点号或文字位置异常")
                self.log("vertices_csv", vertex_csv(rows))
            else:
                self.log("ownership", ownership(items))
                if name == "seed":
                    self.log("distribution", distribution(items))
                    self.log("baseline", {"pid": self.pid, "target": self.target, "snapshot": after, "roles": roles})

        self.execute(name, plan, len(specs), check, keep=name == "seed")


    def changes_case(self, name):
        items = self.items
        updates = {}
        if name == "strings":
            require(digest(BOOK) == BOOK_SHA, "台账已变化")
            ledger = read_ledger(BOOK, sheets=["分区"], first_row=2, id_column="A", class_column="B")
            check = reconcile(distribution(items)[:2], ledger, region_classes={"W": "西区", "E": "东区"})
            self.log("before_ledger", check)
            require(check["ok"] and check["by_status"] == {"match": 2}, "台账与初始分区不匹配")
            def transform(kind, role, dx):
                target = items[role]
                return {"op": kind, "targets": [{"handle": target["handle"], "etag": target["etag"]}],
                        "delta": [dx, 0, 0]}
            args = {"operations": [transform("copy", "short", -5000), transform("move", "long", 5000)]}
            self.log("arguments", args)
            plan = self.ops.validate("update_entities_batch", args)
            updates["long"] = {"vertices": [[x + 5000, y, z] for x, y, z in items["long"]["vertices"]]}
        elif name == "zones":
            for key in ("west", "east"):
                updated = [[15100 if x == 15000 else x, y, z] for x, y, z in items[key]["vertices"]]
                updates[key] = {"vertices": updated}
            updates["inv1"] = {"text": "IV-011", "color_index": 6}
        elif name == "colors":
            report = ownership(items)
            self.log("before_ownership", report)
            for i, row in enumerate(report):
                if row["status"] == "unique":
                    updates[f"support{i}"] = {"color_index": 2 if row["routes"][0] == items["main"]["handle"] else 3}
            require(set(updates) == {"support0", "support1", "support2", "support4", "support5", "support6"},
                    "改色范围异常")
        elif name == "cables":
            updates["tag1"] = {"text": "TX-001 2500kVA"}
            updates["feed1"] = {"vertices": [[11000, 5000, 0], [11000, 4500, 0], [11700, 4600, 0]]}
        else:
            raise ValueError("未定义工程场景")
        targets = {items[key]["handle"] for key in updates}
        if name != "strings":
            patches = [{"handle": items[key]["handle"], "before": {k: items[key][k] for k in values},
                        "after": values} for key, values in updates.items()]
            self.log("changes", patches)
            plan = preview_changes(self.ops, patches, allowed_handles=targets)

        def verify(receipt):
            after = self.snapshot()
            new = set(after) - set(self.before)
            require(set(receipt["handles"]) == targets | new and set(self.before) <= set(after)
                    and len(new) == int(name == "strings"), "变更或新建数量不符")
            require(all(after[h] == row for h, row in self.before.items() if h not in targets), "未选对象发生变化")
            rows = {k: after[v["handle"]] for k, v in items.items()}
            for key, values in updates.items():
                original = {k: v for k, v in items[key].items() if k != "etag"}
                require(match({**original, **values}, rows[key]), f"{key} 原值保护或目标值错误")
            if name == "strings":
                rows["copy"] = after[next(iter(new))]
                short = {k: v for k, v in rows["short"].items() if k not in ("handle", "etag")}
                short["vertices"] = [[x - 5000, y, z] for x, y, z in short["vertices"]]
                require(match(short, rows["copy"]), "短串副本坐标或颜色异常")
                self.log("distribution", distribution(rows))
            elif name == "zones":
                require({tuple(p) for p in rows["west"]["vertices"]} & {tuple(p) for p in rows["east"]["vertices"]}
                        == {(15100, 0, 0), (15100, 4000, 0)}, "共边不一致")
                self.log("distribution", distribution(rows))
            elif name == "colors":
                self.log("ownership", ownership(rows))
            else:
                self.log("cable_link", {"id": "TX-001", "label": rows["tag1"], "cable": rows["feed1"]})
        self.execute(name, plan, len(targets) + int(name == "strings"), verify)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--alias", choices=("A", "C", "E"), required=True)
    parser.add_argument("--seed-log", help="本次 seed 通过后的 JSONL 文件名，不含路径")
    parser.add_argument("case", choices=("piles", "vertices", "tray", "seed", *BASED, "equipment"))
    args = parser.parse_args()
    require(args.pid > 0 and re.fullmatch(r"[A-Za-z0-9_-]{1,64}", args.run)
            and re.fullmatch("[0-9a-f]{32}", args.session), "请指定 Lab 进程、会话和实验编号")
    require((args.case == "equipment") == (args.alias == "E"), "设备属性仅限 E，其余仅限 A 或 C")
    require((args.case in BASED) == bool(args.seed_log), "仅基线变更场景需要 --seed-log")
    out = ROOT / "reports/runs" / f"engineering-{args.run}-{args.alias}-{args.case}-{uuid4().hex}.jsonl"
    print(out, flush=True)
    with out.open("x", encoding="utf-8") as stream:
        case = Engineering(args.run, args.pid, args.session, stream)
        with case.cad:
            try:
                case.begin(args)
                if args.case == "equipment":
                    equipment(case, args)
                elif args.case in BASED:
                    case.changes_case(args.case)
                else:
                    case.create(args.case)
                case.log("pass", args.case)
            except Exception as exc:
                case.log("failed", {"error": str(exc), "requestId": getattr(exc, "request_id", None)})
                raise
    print("PASS", args.case, flush=True)


def equipment(case, args):
    from block_cases import Lab, baseline

    lab = Lab(args, "E", case.cad, case.log)
    before, ids, native, _, _, first, second = baseline(lab)
    key = ids["ID-0001"]["handle"]
    change = {"handle": key, "before": {"attributes": {"KEEP": "KEEP-0001"}},
              "after": {"attributes": {"KEEP": "TX-001-2500kVA"}}}
    case.log("attribute_mapping", change)
    plan = preview_changes(case.ops, [change], allowed_handles={key})
    require(lab.audit()["digest"] == before["digest"], "预检改变 E 基线")

    def verify(receipt):
        require(receipt["handles"] == [key], "设备属性回执错误")
        after = lab.audit()
        expected = {r["handle"]: {**r, "keep": "TX-001-2500kVA" if r["handle"] == key else r["keep"]}
                    for r in before["rows"]}
        require(after["count"] == 1002 and len(after["rows"]) == 1000
                and expected == {r["handle"]: r for r in after["rows"]} and after["paths"] == before["paths"],
                "其他属性或嵌套参照变化")
        observed = case.ops.refreshed().entities(handles=[key, ids["ID-0002"]["handle"]],
                                                 fields=["attributes", "position", "name"])
        require(len(observed) == 2, "两台设备核对数量错误")
        for row in observed:
            vals = {a["tag"]: a["text"] for a in row["attributes"]}
            old = expected[row["handle"]]
            require(vals == {"KEEP": old["keep"], "ID": old["id"]} and row["position"] == old["position"]
                    and row["name"] == "M24_TAGGED", "指定设备或相邻设备属性不符")
        case.log("equipment_check", observed)

    def restored():
        lab.ops = case.ops.refreshed()
        state, _, blocks, _, _, one, two = baseline(lab)
        require(state["digest"] == before["digest"] and blocks == native and one == first and two == second,
                "撤销后 E 基线不一致")

    case.execute("equipment", plan, 1, verify, restored=restored)


if __name__ == "__main__":
    main()
