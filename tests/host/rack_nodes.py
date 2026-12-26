"""P01，普通支架节点几何示意，仅用于毫米制 B 合成图，不提供结构设计参数。"""

import argparse
from dataclasses import replace
import hashlib
import json
import math
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "examples/python"), str(ROOT / "src/gcadai-python")]
from mdi import Case, require
from parameters import model
from parametric_frame import Frame, TOL, check_geometry, near
from plain_frame import by_handle, frame_entities, SCALE, STYLE
from gcadai import make_request
from gcadai.operations import Operations

BASE = Frame(x=10000, y=10000)
EDIT = replace(BASE, span=6000, right_height=3600)
WINDOW = [9000, 8800, 16000, 14000]
STYLE_KEYS = ("color_index", "linetype", "linetype_scale", "lineweight")


def drawing(frame):
    rows = frame_entities(frame)
    a, b = rows["b1"]["start"], rows["b1"]["end"]
    dx, dy = b[0] - a[0], b[1] - a[1]
    length = math.hypot(dx, dy)
    ux, uy = dx / length, dy / length

    def line(name, start, end):
        rows[name] = dict(type="Line", layer="0", start=start, end=end)

    for i, fraction in enumerate((0.25, 0.75), 1):
        foot = [a[0] + fraction * dx, a[1] + fraction * dy, frame.z]
        head = [foot[0] - 160 * uy, foot[1] + 160 * ux, frame.z]
        line(f"web{i}", foot, head)
        line(f"cap{i}", [head[0] - 120 * ux, head[1] - 120 * uy, frame.z],
             [head[0] + 120 * ux, head[1] + 120 * uy, frame.z])
    line("tie", [frame.x, frame.y + frame.left_height / 2, frame.z], rows["web2"]["start"].copy())
    return rows


def marker(rows):
    found = [r for r in rows if r["type"] == "Line" and r["layer"] == "M2_B"
             and near(r["start"], [2000, 0, 0]) and near(r["end"], [2000, 500, 0])]
    require(len(found) == 1 and found[0]["etag"] and found[0]["visible"], "B 图标记异常")
    return found[0]


def identify(rows, frame):
    sample = marker(rows)
    expected = drawing(frame)
    require(len(by_handle(rows)) == len(expected) + 1, "模型出现额外对象或节点缺失")
    parts = {}
    for key, spec in expected.items():
        match = [r for r in rows if r["type"] == spec["type"] and near(r["start"], spec["start"])
                 and near(r["end"], spec["end"])]
        require(len(match) == 1, f"{key} 端点匹配不唯一")
        row = parts[key] = match[0]
        check_geometry(row, spec)
        require(row["etag"] and row["visible"], f"{key} 缺指纹或不可见")
        if key == "d1":
            require(row["dim_scale"] == SCALE and row["dim_lfac"] == 1 and row["text"] in ("", "<>"),
                    "原生标注比例或文字异常")
        else:
            require(all(row[k] == sample[k] for k in STYLE_KEYS), f"{key} 线样式变化")
    require(len(by_handle(parts.values())) == len(parts), "构件共用句柄")
    # 用读回点独立复核梁上位置、垂直度、托板中心和拉杆连接。
    a, b = parts["b1"]["start"], parts["b1"]["end"]
    length = math.dist(a, b)
    for i in (1, 2):
        web, cap = parts[f"web{i}"], parts[f"cap{i}"]
        p, q = web["start"], web["end"]
        center = [(x + y) / 2 for x, y in zip(cap["start"], cap["end"])]
        projection = sum((y - x) * (v - u) for x, y, u, v in zip(p, q, a, b)) / length
        require(abs(math.dist(a, p) - length * (2*i - 1)/4) <= TOL and abs(projection) <= TOL and
                abs(math.dist(p, q) - 160) <= TOL and near(center, q) and
                abs(math.dist(cap["start"], cap["end"]) - 240) <= TOL, "檩托定位异常")
    midpoint = [(x+y)/2 for x, y in zip(parts["p1"]["start"], parts["p1"]["end"])]
    require(near(parts["tie"]["start"], midpoint) and near(parts["tie"]["end"], parts["web2"]["start"]),
            "拉杆端点未连接")
    return parts


def plan(rows, creating):
    sample = marker(rows)
    if creating:
        require(len(rows) == 1, "仅允许在初始 B 图创建一次")
        specs = drawing(BASE)
        for item in specs.values():
            if item["type"] == "Line":
                item["style_from"] = {k: sample[k] for k in ("handle", "etag")}
        return "create_entities_batch", {"entities": list(specs.values())}
    old = identify(rows, BASE)
    updates = []
    for key, shape in drawing(EDIT).items():
        if key != "p1":
            updates.append(dict(handle=old[key]["handle"], etag=old[key]["etag"],
                                set={k: v for k, v in shape.items() if k not in ("type", "layer", "dim_style")}))
    return "update_entities_batch", {"updates": updates}


class Rack(Case):
    def state(self):
        state = self.cad.current(self.path("B"))
        a = state["active"]
        require(not state["blocked"] and state["pendingWriteId"] is None and a["unit"] == "mm" and
                a["insunits"] == 4 and a["target"]["space"] == "model" and a["writeEnabled"] and
                a["undoRecording"] and not a["isReadOnly"] and a["cmdActive"] == 0, "B 图未获准或状态异常")
        self.log("status", state)
        return state

    def snapshot(self):
        ops = Operations(self.cad, self.path("B"))
        rows = model(ops)
        self.log("snapshot", rows)
        return ops, rows

    def preview(self, target, baseline):
        def environment():
            ops, rows = self.snapshot()
            active = self.state()["active"]
            selected = ops.read("get_selection", {"fields": ["handle"]})["result"]
            require(selected["count"] == len(selected["entities"]), "预选集不完整")
            return (rows, ops.read("get_layers")["result"], selected["entities"],
                    [active[k] for k in ("target", "layout", "ucs", "backgroundPlot", "dbmod")])

        identify(baseline, BASE)
        current = environment()
        require(current[0] == baseline, "导出前图元改变")
        request = make_request("preview", target=target, window=WINDOW,
                               coordinates={"frame": "WCS", "unit": "mm", "angleUnit": "deg"})
        self.log("preview_request", request)
        reply = self.cad.send(request, timeout=120)
        self.log("preview_response", reply)
        require(current == environment() and reply["ok"] and not reply.get("replayed"), "预览失败或环境发生变化")
        data = reply["data"]
        path = Path(data["path"]).resolve(strict=True)
        require(path.parent == (ROOT / "sandbox/previews").resolve() and path.suffix.lower() == ".png" and
                data["window"] == WINDOW and data["bytes"] == path.stat().st_size and
                min(data["width"], data["height"]) > 0, "预览范围或文件不符")
        self.log("png", {"path": str(path), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()})
        print(path, flush=True)

    def execute(self, mode, dry):
        state = self.state()["active"]
        target = state["target"]
        ops, baseline = self.snapshot()
        if mode == "preview":
            return self.preview(target, baseline)
        creating = mode == "create"
        require(not creating or state["dbmod"] == 0, "B 图初始 DBMOD 非零")
        require(any(x["name"] == STYLE and x["linear_factor"] == 1 and x["text_height"] > 0
                    for x in ops.read("catalog")["result"]["dimension_details"]), "缺少合适标注样式")
        method, args = plan(baseline, creating)
        self.log("intended", {"method": method, "args": args})
        result = ops.validate(method, args)
        self.log("dry_run", result)
        preview = result["preview"]
        count = 9 if creating else 8
        now = self.state()["active"]
        require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == count
                and not preview["new_layers"] and model(ops) == baseline and
                all(now[k] == state[k] for k in ("dbmod", "target", "revision")), "预演范围或图纸状态异常")
        if dry:
            return

        def verify(reply):
            self.log("commit_readback", reply)
            receipt = reply["data"]["receipt"]
            require(reply["committed"] and not reply["saved"] and reply["data"]["verified"] and
                    receipt["plan_id"] == result["validationId"] and receipt["affected_count"] == count, "回执异常")
            _, rows = self.snapshot()
            parts = identify(rows, BASE if creating else EDIT)
            require(marker(rows) == marker(baseline), "非目标标记线改变")
            if not creating:
                original = identify(baseline, BASE)
                require(parts["p1"] == original["p1"] and all(
                    parts[k]["handle"] == original[k]["handle"] and parts[k]["etag"] != original[k]["etag"]
                    for k in parts if k != "p1"), "左柱改变、对象被替换或有漏改")
            handles = {r["handle"] for k, r in parts.items() if creating or k != "p1"}
            require(len(receipt["handles"]) == count and set(receipt["handles"]) == handles, "写入范围不符")
            self.log("verified_parts", parts)

        rid = uuid4().hex
        self.log("pending", {"requestId": rid, "plan": result["validationId"], "target": target})
        reply = ops.apply(result["validationId"], request_id=rid, verify=verify)
        self.log("apply", reply)
        require(reply["ok"] and reply["requestId"] == rid, f"提交未核实，请按原编号 {rid} 查询")
        if creating:
            return
        require(self.state()["undoableRequestId"] == rid, "撤销资格失效")
        request = make_request("undo", target=target, referenceId=rid)
        self.log("pending_undo", request)

        def restored(reply):
            self.log("undo_readback", reply)
            data = reply["data"]
            require(data["referenceId"] == rid and data["verified"] and data["undone"] and
                    self.snapshot()[1] == baseline, "一次 U 后未恢复原始图元")
        reply = self.cad.send(request, verify=restored)
        self.log("undo", reply)
        require(reply["ok"], "撤销状态未核实，禁止再次撤销")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("mode", choices=("create", "edit", "preview"))
    parser.add_argument("--dry-run", action="store_true")
    args = parser.parse_args()
    require(args.pid > 0 and args.session.strip() and re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", args.run),
            "必须指定本轮试验目录、PID 和会话")
    require(not args.dry_run or args.mode != "preview", "preview 只用于原生 PNG")
    path = ROOT / "sandbox/m2" / args.run / "B/同名测试.dwg"
    require(path.resolve(strict=True) == path and path.is_file(), "试验 B 图路径异常")
    log = ROOT / "reports/runs" / f"rack-nodes-{args.run}-{args.mode}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as output:
        case = Rack(args.run, args.pid, args.session, output)
        with case.cad:
            try:
                case.execute(args.mode, args.dry_run)
                case.log("pass", args.mode)
            except BaseException as error:
                case.log("stopped", str(error))
                raise
    print("PASS", args.mode, "dry-run" if args.dry_run else "")


if __name__ == "__main__":
    main()
