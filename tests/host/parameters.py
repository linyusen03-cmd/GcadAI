"""Opt-in V1.2 B/J Lab rehearsal. Never opens, switches, saves or closes a drawing."""

import argparse
import json
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "src/gcadai-python"), str(ROOT / "examples/python")]
from gcadai import Client, make_request
from gcadai.operations import Operations
from parametric_frame import (Frame, GROUP_ID, ROLES, candidates, check_geometry, checked_frame,
                              create_group, read_group, require, unique_candidate, update_group)


def fixture(run, pid, alias, mode):
    require(re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", run), "无效的试验目录名。")
    require(alias == "D" or (alias == "G" and mode in ("inspect", "reopened")), "该模式不允许此图纸。")
    base = ROOT / "sandbox" / "m2" / run
    path = base / alias / "同名测试.dwg"
    require(path.resolve(strict=True) == path and path.is_file(), "试验图路径不符。")
    ready = json.loads((base / "lab/ready.json").read_text(encoding="utf-8"))
    require(ready["pid"] == pid, "进程与本轮 Lab 不符。")
    return path


def check_endpoint(cap, path):
    paths = set(cap["testPaths"])
    require(cap["protocol"] == 2 and cap["sandboxOnly"] is True and cap["inspectionOnly"] is False,
            "仅接受隔离测试端点。")
    require(str(path) in paths and any(paths == {str(path.parents[1] / k / path.name) for k in keys}
                                      for keys in ("ABCDEF", "ABCDEFG")), "试验图白名单不符。")


def model(ops):
    result = ops.read("query_entities", {"limit": 1000})["result"]
    rows = result["entities"]
    require(result["count"] == len(rows) and result.get("next_offset") is None, "模型读取不完整。")
    return sorted(rows, key=lambda r: r["handle"])


def check_members(rows, members, frame, *, preview=False):
    expected = {m["id"]: m for m in create_group(frame)["members"]}
    require(len(members) == 4 and {m["id"] for m in members} == ROLES.keys(), "支架成员不完整。")
    if not preview:
        match = unique_candidate(rows)
        require(len(rows) == 4 and match["handles"] == {m["id"]: m["handle"] for m in members},
                "实际构件与组合标识不一致。")
    native = {r["handle"]: r for r in rows}
    for member in members:
        key = member["id"]
        intended = expected[key]
        require(member["role"] == intended["role"], "角色不符。")
        check_geometry(member["expected" if preview else "actual"], intended["entity"])
        if not preview:
            actual = native[member["handle"]]
            check_geometry(actual, intended["entity"])
            require(actual["etag"] == member["etag"], "现场与组合内图元摘要不符。")


class Case:
    def __init__(self, client, path, log):
        self.cad, self.path, self.log = client, str(path), log
        cap = client.call("capabilities")
        check_endpoint(cap, path)
        self.log("capabilities", cap)
        self.target = self.state()["active"]["target"]

    def state(self, writing=False):
        state = self.cad.current(self.path)
        a = state["active"]
        require(a["insunits"] == 4 and a["unit"] == "mm" and a["target"]["space"] == "model" and
                a["cmdActive"] == 0 and not state["blocked"], "单位、模型空间或命令状态不符。")
        if writing:
            require(a["writeEnabled"] is True and a["isReadOnly"] is False and
                    a["target"] == self.target and a["undoRecording"], "无可用写授权或撤销保护。")
        self.log("status", state)
        return state

    def read(self, ops, frame):
        group = read_group(ops)
        rows = model(ops)
        self.log("read_group", group)
        self.log("native_rows", rows)
        require(checked_frame(group) == frame, "现场参数或几何不符。")
        check_members(rows, group["members"], frame)
        return group, rows

    def submit(self, ops, method, args, goal, original=None, preview_only=False):
        state = self.state(True)["active"]
        initial = model(ops)
        plan = ops.validate(method, args)
        self.log("preview", plan)
        report = plan["preview"]
        require(report["dry_run"] and not report["committed"] and report["group_id"] == GROUP_ID and
                report["affected_count"] == 4 and report["parameters"] == goal.parameters(), "预演范围不符。")
        check_members([], report["members"], goal, preview=True)
        if original:
            require(report["group_etag"] == original["group_etag"] and
                    {m["id"]: m["handle"] for m in report["members"]} ==
                    {m["id"]: m["handle"] for m in original["members"]}, "预演对象不符。")
        after = self.state(True)["active"]
        require(model(ops) == initial and state["dbmod"] == after["dbmod"] and
                state["revision"] == after["revision"], "预演改变了图纸。")
        if preview_only:
            return None

        def verify(reply):
            self.log("committed", reply)
            require(reply["data"]["verified"] and reply["data"]["changed"] and not reply["saved"],
                    "宿主尚未验证修改。")
            receipt = reply["data"]["receipt"]
            current, _ = self.read(Operations(self.cad, self.path), goal)
            require(receipt["group_etag"] == current["group_etag"] and receipt["plan_id"] == plan["validationId"] and
                    receipt["members"] == current["members"] and receipt["count"] == 4 and
                    current["version"] == (original["version"] + 1 if original else 1), "回执与独立读取不符。")
            if original:
                require({r["id"]: r["handle"] for r in current["members"]} ==
                        {r["id"]: r["handle"] for r in original["members"]}, "联动修改替换了图元。")

        rid = uuid4().hex
        self.log("prepared", {"requestId": rid, "method": method, "args": args, "target": self.target})
        result = ops.apply(plan["validationId"], request_id=rid, verify=verify)
        self.log("confirmed", result)
        require(result["ok"] and result["requestId"] == rid, f"提交未核清，停止操作，请查原编号 {rid}。")
        return rid

    def run(self, mode):
        ops = Operations(self.cad, self.path)
        if mode == "inspect":
            matches = candidates(model(ops))
            self.log("candidates", matches)
            print(json.dumps({"candidates": matches, "unique": len(matches) == 1}, ensure_ascii=False))
            return
        catalog = ops.read("catalog")["result"]
        require("ISO-25" in catalog["dimension_styles"] and "Standard" in catalog["text_styles"],
                "试验图缺少预期标注或文字样式。")
        if mode in ("preview", "create", "roundtrip"):
            require(not model(ops), "初始试验图必须为空，不覆盖已有对象。")
            style = next(row for row in catalog["dimension_details"] if row["current"])
            require(style["name"] == "ISO-25" and style["text_height"] > 0 and style["linear_factor"] == 1,
                    "当前试验标注样式不适用。")
            # 125 mm model-space height makes the native dimension readable in the full rack window.
            group = create_group(style=style["name"], dim_scale=125 / style["text_height"])
            self.submit(ops, "create_group", group, Frame(), preview_only=mode == "preview")
            if mode != "roundtrip":
                return
            ops = Operations(self.cad, self.path)
        else:
            require(mode == "reopened", "未知模式。")
        baseline = self.read(ops, Frame())
        group = baseline[0]
        request_id = self.submit(ops, "update_group", update_group(group, span=6000), Frame(span=6000), group)
        state = self.state(True)
        require(state["undoableRequestId"] == request_id, "当前撤销对象已改变。")
        request = make_request("undo", target=self.target, referenceId=request_id)
        self.log("undo_request", request)

        def verify_undo(reply):
            self.log("undo", reply)
            data = reply["data"]
            require(data["undone"] and data["verified"] and data["referenceId"] == request_id,
                    "宿主未核实对应操作的撤销。")
            restored = self.read(Operations(self.cad, self.path), Frame())
            require(restored == baseline, "撤销后的组合或图元与更新前不同。")

        response = self.cad.send(request, verify=verify_undo)
        self.log("undo_confirmed", response)
        require(response["ok"], "撤销状态未核清，停止操作。")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--alias", choices=("D", "G"), default="D")
    parser.add_argument("mode", choices=("preview", "inspect", "create", "roundtrip", "reopened"))
    args = parser.parse_args()
    path = fixture(args.run, args.pid, args.alias, args.mode)
    out = ROOT / "reports/runs" / f"parameters-{args.run}-{args.alias}-{args.mode}-{uuid4().hex}.jsonl"
    out.parent.mkdir(exist_ok=True, parents=True)
    print(out, flush=True)
    with out.open("x", encoding="utf-8") as evidence:
        def log(stage, data):
            evidence.write(json.dumps({"time": time.time(), "stage": stage, "data": data},
                                      ensure_ascii=False, allow_nan=False) + "\n")
            evidence.flush()
        with Client.connect(pid=args.pid, session_id=args.session) as client:
            Case(client, path, log).run(args.mode)
            log("pass", args.mode)
    print("PASS", args.mode)


if __name__ == "__main__":
    main()
