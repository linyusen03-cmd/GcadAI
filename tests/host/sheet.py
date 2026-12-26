"""仅限已激活的 Lab A 或未分配导出任务的 D 合成空图。创建、编辑并一次 U、PNG、CSV 分步执行。"""

import argparse
import csv
import hashlib
import json
import math
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from mdi import Case, require
from gcadai import make_request
from gcadai.operations import Operations


RUNS = ROOT / "reports/runs"
WINDOW = [-200, -200, 11200, 6400]
FIELDS = ("type handle layer etag bounds color_index start end center radius position vertices bulges widths "
          "length area normal elevation closed text contents height width rotation alignment alignment_point "
          "text_style arrow dim_style dim_lfac dim_scale text_position measurement dim_line_point").split()
EDIT = ("title", "notes", "profile", "aligned", "rotated")


def sheet(edited=False):
    x = 7000 if edited else 6000
    title = (dict(text="节点详图  B", position=[10400, 5600, 0], height=260, alignment="MiddleRight", rotation=3)
             if edited else dict(text="节点详图  A", position=[480, 5480, 0], height=300))
    notes = ("安装孔 Φ800 ±1\\P单位 mm" if edited else "安装孔 Φ800 ±2\\P单位 mm")
    dimension = dict(dim_style="ISO-25", dim_scale=55)
    rotated = (dict(start=[1000, 4000, 0], end=[x, 4000, 0], rotation=0, dim_line_point=[4000, 4600, 0])
               if edited else dict(start=[1000, 1400, 0], end=[1000, 4000, 0], rotation=90,
                                   dim_line_point=[450, 2700, 0]))
    items = {
        "frame": dict(type="Polyline", closed=True,
                      vertices=[[0, 0, 0], [11000, 0, 0], [11000, 6200, 0], [0, 6200, 0]]),
        "rule": dict(type="Polyline", closed=False, vertices=[[0, 5100, 0], [11000, 5100, 0]]),
        "title": dict(type="Text", text_style="Standard", **title),
        "notes": dict(type="MText", text_style="Standard", contents=notes,
                      position=[8100, 4150, 0], width=2600, height=170),
        "hole": dict(type="Circle", center=[4600, 2700, 0], radius=400),
        "leader": dict(type="Leader", arrow=True, dim_style="ISO-25", dim_scale=55,
                       vertices=[[5000, 2700, 0], [7600, 3300, 0], [10300, 3300, 0]]),
        "profile": dict(type="Polyline", closed=True, bulges=[0, 1, 0, 0],
                        vertices=[[1000, 1400, 0], [x, 1400, 0], [x, 4000, 0], [1000, 4000, 0]]),
        "aligned": dict(type="AlignedDimension", start=[1000, 1400, 0], end=[x, 1400, 0],
                        dim_line_point=[(1000+x)/2, 700, 0], **dimension),
        "rotated": dict(type="RotatedDimension", **rotated, **dimension),
    }
    return {key: dict(layer="0", **spec) for key, spec in items.items()}


def modifications():
    source = sheet(True)
    return {
        "title": {k: source["title"][k] for k in ("text", "height", "position", "alignment", "rotation")},
        "notes": {"contents": source["notes"]["contents"]},
        "profile": {"vertices": source["profile"]["vertices"]},
        "aligned": {k: source["aligned"][k] for k in ("start", "end", "dim_line_point")},
        "rotated": {k: source["rotated"][k] for k in ("start", "end", "dim_line_point", "rotation")},
    }


def close(a, b):
    if isinstance(a, (float, int)) and type(a) is not bool:
        return type(b) in (int, float) and math.isclose(a, b, rel_tol=1e-10, abs_tol=1e-6)
    if isinstance(a, list):
        return isinstance(b, list) and len(a) == len(b) and all(close(x, y) for x, y in zip(a, b))
    return a == b


def verify_sheet(rows, edited):
    specs = sheet(edited)
    require(rows.keys() == specs.keys(), "图元角色或数量不符")
    checks = []
    for role, spec in specs.items():
        actual = rows[role]
        expected = spec.copy()
        if role == "title" and edited:
            expected["alignment_point"] = expected.pop("position")
        if role in ("aligned", "rotated"):
            axis = 0 if expected.get("rotation", 0) == 90 else 1
            require(close(expected.pop("dim_line_point")[axis], actual["dim_line_point"][axis]),
                    "尺寸线所在直线不符")
            expected["measurement"] = 6000 if edited else (5000 if role == "aligned" else 2600)
            expected["dim_lfac"] = 1
            require(actual["text"] in ("", "<>"), "不允许字面量覆盖尺寸")
        if role == "profile":
            span = 6000 if edited else 5000
            expected["length"] = 2 * span + 2600 + math.pi * 1300
            expected["area"] = span * 2600 + math.pi * 1300**2 / 2
            expected["widths"] = [[0, 0]] * 4
            expected["normal"] = [0, 0, 1]
            expected["elevation"] = 0
        if role == "frame":
            expected.update(area=11000 * 6200, length=34400)
        if role == "rule":
            expected["length"] = 11000
        if role == "notes":
            plain = actual["text"].replace("\r\n", "\n").replace("\r", "\n")
            require(plain == spec["contents"].replace("\\P", "\n"), "多行显示文本与原文不符")
        for field, value in expected.items():
            require(close(value, actual.get(field)), f"{role}.{field} 实际为 {actual.get(field)!r}，预期 {value!r}")
        checks.append({"handle": actual["handle"], "expect": expected})
    return checks


class Sheet(Case):
    def state(self, writable=False):
        state = self.cad.current(self.path(self.alias))
        a = state["active"]
        require(a["target"] == self.target and a["unit"] == "mm" and a["insunits"] == 4
                and self.target["space"] == "model" and a["quiescent"] and a["editorQuiescent"]
                and not a["isReadOnly"] and a["cmdActive"] == 0 and not state["blocked"]
                and not state["dispatchStalled"] and all(d["path"] in self.allowed for d in state["documents"]),
                "测试图状态不满足要求")
        if writable:
            require(a["writeEnabled"] and a["undoRecording"] and not state["pendingWriteId"], "当前不可提交")
        self.log("status", state)
        return state

    def query(self, method, **args):
        data = Operations(self.cad, self.path(self.alias)).read(method, args)
        self.log(method, {"args": args, "data": data})
        return data["result"]

    def snapshot(self):
        start = self.state()["active"]
        full = self.query("query_entities", fields=FIELDS, limit=20)
        entities = {r["handle"]: r for r in full["entities"]}
        require(full["count"] == len(entities) == len(full["entities"]) and full["next_offset"] is None,
                "数量或分页异常")
        model = self.lab("status")["model"]
        require(model["path"] == self.path(self.alias) and model["count"] == len(entities)
                and {r["handle"] for r in model["entities"]} == set(entities), "Lab 对象清单不符")
        for item in model["entities"]:
            row = entities[item["handle"]]
            require(item["layer"] == row["layer"], "Lab 图层不符")
            feature = item["feature"]
            if row["type"] == "Circle":
                require(close(row["center"], feature["center"]) and close(row["radius"], feature["radius"]),
                        "Lab 圆心或半径不符")
            elif row["type"] == "AlignedDimension":
                require(close(row["measurement"], feature["value"]) and close(row["start"], feature["a"])
                        and close(row["end"], feature["b"]), "Lab 对齐尺寸不符")
        require(start["revision"] == self.state()["active"]["revision"], "读取期间版本变化")
        return entities

    def begin(self, args):
        self.alias = args.alias
        require(self.alias == "A" or (self.alias == "D" and not (self.base / "lab/export.local").exists()),
                "参数组导出试验占用 D 图，请勿进行图面演练")
        path = Path(self.path(self.alias))
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "测试图路径异常")
        self.cad.timeout = 120
        self.allowed = set(self.cad.call("capabilities")["testPaths"])
        self.target = self.cad.current(str(path))["active"]["target"].copy()
        self.initial = self.state(True)["active"]
        self.ops = Operations(self.cad, str(path))
        if args.case == "create":
            require(self.initial["dbmod"] in (0, 1), "初始 DBMOD 必须为 0 或 1")
            self.expect(self.alias, empty=True)
            catalog = self.query("catalog")
            require("Standard" in catalog["text_styles"] and "ISO-25" in catalog["dimension_styles"],
                    "样本要求 Standard 文字和 ISO-25 尺寸样式")
            self.before = self.snapshot()
            require(not self.before, "仅允许指定空白样本")
            return
        path = RUNS / args.baseline
        require(path.resolve(strict=True).parent == RUNS.resolve() and path.name == args.baseline
                and re.fullmatch(f"sheet-{self.run}-create-[0-9a-f]{{32}}\\.jsonl", path.name), "基线日志路径不符")
        events = [json.loads(s) for s in path.read_text(encoding="utf-8").splitlines()]
        require(events[-1]["stage"] == "pass" and events[-1]["data"] == "create", "创建未核实")
        base, = [r["data"] for r in events if r["stage"] == "baseline"]
        require(base["pid"] == self.pid and base["target"] == self.target, "非原进程、会话或激活")
        self.roles = base["roles"]
        self.before = self.snapshot()
        require(self.before == base["rows"] and set(self.roles.values()) == set(self.before)
                and len(self.before) == 9, "对象或指纹已经变化")
        verify_sheet(self.named(self.before), False)
        self.log("source", {"file": path.name, "sha256": hashlib.sha256(path.read_bytes()).hexdigest()})

    def named(self, rows):
        return {k: rows[h] for k, h in self.roles.items()}


    def write(self, edited, *, preview_edited=False):
        if edited:
            method = "update_entities_batch"
            updates = [{"handle": self.roles[key], "etag": self.before[self.roles[key]]["etag"], "set": changes}
                       for key, changes in modifications().items()]
            payload = {"updates": updates}
        else:
            method = "create_entities_batch"
            payload = {"entities": list(sheet().values())}
        n = len(EDIT) if edited else len(sheet())
        self.log("requested", {"target": self.target, "method": method, "args": payload})
        plan = self.ops.validate(method, payload)
        self.log("preview", plan)
        preview = plan["preview"]
        require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == n
                and self.snapshot() == self.before, "预检范围或原图有变化")
        now = self.state(True)["active"]
        require(now["revision"] == self.initial["revision"] == plan["revision"]
                and now["dbmod"] == self.initial["dbmod"], "预检后版本或修改标识变化")
        ref = uuid4().hex
        self.log("pending", {"requestId": ref, "validationId": plan["validationId"], "target": self.target})

        def check(reply):
            self.log("commit", reply)
            data = reply["data"]
            receipt = data["receipt"]
            handles = receipt["handles"]
            require(reply["committed"] and not reply["saved"] and data["verified"] and data["changed"]
                    and receipt["document_id"] == self.target["documentId"]
                    and receipt["plan_id"] == plan["validationId"] and receipt["committed"]
                    and receipt["affected_count"] == len(handles) == len(set(handles)) == n, "业务回执异常")
            after = self.snapshot()
            if edited:
                require(set(handles) == {self.roles[k] for k in EDIT} and set(after) == set(self.before)
                        and all(after[h] == row for h, row in self.before.items() if h not in handles),
                        "非目标或句柄发生变化")
            else:
                self.roles = dict(zip(sheet(), handles, strict=True))
                require(set(after) == set(handles), "新增对象范围异常")
            checks = verify_sheet(self.named(after), edited)
            result = self.query("verify_entities", checks=checks, tolerance=1e-6, failures_only=True)
            require(result["ok"] and result["passed"] == 9 and not result["results"], "独立核验失败")
            if not edited:
                self.log("baseline", {"roles": self.roles, "pid": self.pid, "target": self.target, "rows": after})

        confirmed = self.ops.apply(plan["validationId"], request_id=ref, verify=check)
        self.log("confirmed", confirmed)
        require(confirmed["ok"] and not confirmed.get("replayed"), f"提交未确认，保留现场并核查 {ref}")
        state = self.state(True)
        require(state["active"]["dbmod"] & 1 and state["undoableRequestId"] == ref, "修改标识或撤销资格异常")
        if not edited:
            return
        if preview_edited:
            self.before = self.snapshot()
            verify_sheet(self.named(self.before), True)
            self.preview()
            return
        command = make_request("undo", target=self.target, referenceId=ref)
        self.log("undo_request", command)

        def restored(answer):
            self.log("undo", answer)
            data = answer["data"]
            require(data["verified"] and data["undone"] and data["referenceId"] == ref,
                    "撤销来源或回执异常")
            require(self.snapshot() == self.before, "一次 U 未恢复原始九对象")
        result = self.cad.send(command, verify=restored)
        self.log("undo_confirmed", result)
        require(result["ok"] and not result.get("replayed"), "U 未确认，禁止再撤销")
        self.state(True)

    def preview(self):
        def environment():
            state = self.state()
            active = state["active"]
            selected = self.query("get_selection", fields=["handle"], limit=128)
            require(selected["count"] == len(selected["entities"]), "无法取得完整预选集")
            return {"active": {k: active[k] for k in ("target", "layout", "unit", "ucs", "backgroundPlot")},
                    "layers": self.query("get_layers"), "selection": [x["handle"] for x in selected["entities"]]}

        before = environment()
        request = make_request("preview", target=self.target, window=WINDOW,
                               coordinates={"frame": "WCS", "unit": "mm", "angleUnit": "deg"})
        self.log("preview_request", request)
        reply = self.cad.send(request, timeout=120)
        self.log("preview_result", reply)
        after = environment()
        require(before == after and self.snapshot() == self.before, "预览后图层、空间、选择或对象发生变化")
        require(reply["ok"] and not reply.get("replayed"), "未生成预览，已检查现场状态")
        data = reply["data"]
        png = Path(data["path"])
        require(png.resolve(strict=True).parent == (ROOT / "sandbox/previews").resolve()
                and png.suffix.lower() == ".png" and png.stat().st_size == data["bytes"]
                and min(data["width"], data["height"]) > 0 and data["window"] == WINDOW,
                "PNG 路径、范围或尺寸异常")
        self.log("png", {**data, "sha256": hashlib.sha256(png.read_bytes()).hexdigest()})
        print(png, flush=True)

    def export(self, path):
        # 区域过滤只用包围盒初筛，再与全部基线句柄和类型交叉检查。
        area = self.query("query_entities", bbox=WINDOW, bbox_mode="intersects", fields=FIELDS, limit=20)
        types = self.query("query_entities", types=sorted({r["type"] for r in self.before.values()}),
                           fields=FIELDS, limit=20, summary=True)
        require({r["handle"]: r for r in types["entities"]} == self.before, "按类型导出的数据不完整")
        missing = {h for h, row in self.before.items() if row.get("bounds") is None}
        require({r["handle"] for r in area["entities"]} == self.before.keys() - missing
                and area["unavailable_bounds"] == len(missing), "区域候选与边界缺测清单不符")
        self.log("missing_bounds", sorted(missing))
        records = []
        for role, row in self.named(self.before).items():
            records.append({"role": role, "raw": row.get("contents", row.get("text", "")),
                            "display_text": row.get("text", "") if row["type"] in ("Text", "MText") else "",
                            "override": row.get("text", "") if "Dimension" in row["type"] else "",
                            "measurement_mm": str(row.get("measurement", "")),
                            **{key: json.dumps(row[key], ensure_ascii=False, allow_nan=False, separators=(",", ":"))
                               if key in row else "" for key in FIELDS}})
        with path.open("x", encoding="utf-8-sig", newline="") as stream:
            writer = csv.DictWriter(stream, fieldnames=list(records[0]))
            writer.writeheader()
            writer.writerows(records)
        with path.open(encoding="utf-8-sig", newline="") as stream:
            require(list(csv.DictReader(stream)) == records, "CSV 逐列回读不符")
        require(self.snapshot() == self.before, "导出后对象发生变化")
        self.log("csv", {"path": str(path), "records": len(records),
                         "sha256": hashlib.sha256(path.read_bytes()).hexdigest()})
        print(path, flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--alias", choices=("A", "D"), default="A")
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--baseline", help="同一激活中成功的 create 日志文件名，不含路径")
    parser.add_argument("case", choices=("create", "edit", "preview", "export", "edit-preview"),
                        help="edit 一次撤销，edit-preview 单独确认后改图并保留内存结果出图")
    args = parser.parse_args()
    require(args.pid > 0 and re.fullmatch("[A-Za-z0-9_-]{1,64}", args.run)
            and re.fullmatch("[0-9a-f]{32}", args.session), "Lab 进程或会话参数无效")
    require((args.case != "create") == bool(args.baseline), "只有 create 不使用 --baseline")
    path = RUNS / f"sheet-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(path, flush=True)
    with path.open("x", encoding="utf-8") as out:
        case = Sheet(args.run, args.pid, args.session, out)
        with case.cad:
            try:
                case.begin(args)
                if args.case in ("create", "edit", "edit-preview"):
                    case.write(args.case != "create", preview_edited=args.case == "edit-preview")
                elif args.case == "preview":
                    case.preview()
                else:
                    case.export(path.with_suffix(".csv"))
                case.log("pass", args.case)
            except Exception as exc:
                case.log("failed", {"message": str(exc), "requestId": getattr(exc, "request_id", None)})
                raise
    print("PASS", args.case)


if __name__ == "__main__":
    main()
