"""C 图专用普通支架。prepare 后 inspect，按 --dimension 指定；或 roundtrip --target left|right。"""

import argparse
import json
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "examples/python"), str(ROOT / "src/gcadai-python")]
from gcadai import Client, make_request
from gcadai.operations import Operations
from parameters import Case, model
from parametric_frame import candidates, near, require
from plain_frame import FRAMES, STYLE, create_pair, edit, marker, pair, verify_created, verify_edited


def fixture(run, pid):
    require(re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", run), "试验目录名无效。")
    base = ROOT / "sandbox" / "m2" / run
    path = base / "C" / "同名测试.dwg"
    require(path.resolve(strict=True) == path and path.is_file(), "C 图路径不符。")
    ready = json.loads((base / "lab/ready.json").read_text(encoding="utf-8"))
    require(ready["pid"] == pid, "Lab 进程不符。")
    return path


class PlainCase(Case):
    def __init__(self, client, path, log):
        require(path.parent.name == "C" and path.name == "同名测试.dwg", "只允许当前 C 试验图。")
        super().__init__(client, path, log)

    def snapshot(self):
        ops = Operations(self.cad, self.path)
        rows = model(ops)
        self.log("snapshot", {"marker": marker(rows), "rows": rows})
        return ops, rows

    def batch(self, ops, before, *, dimension=None, preview_only=False):
        state = self.state(True)["active"]
        styles = ops.read("catalog")["result"]["dimension_details"]
        require(any(s["name"] == STYLE and s["linear_factor"] == 1 and s["text_height"] > 0 for s in styles),
                "ISO-25 样式不适用。")
        if dimension is None:
            method, args = "create_entities_batch", create_pair(before)
            expected_count = 8
        else:
            method = "update_entities_batch"
            side, args = edit(before, dimension)
            expected_count = 3
            self.log("selected", {"dimension": dimension, "side": side, "args": args})
        plan = ops.validate(method, args)
        self.log("preview", plan)
        p = plan["preview"]
        require(p["dry_run"] and not p["committed"] and not p["new_layers"] and
                p["count"] == p["affected_count"] == expected_count, "预演数量或类型有误。")
        if dimension is not None:
            require({r["handle"] for r in p["updates"]} == {r["handle"] for r in args["updates"]},
                    "预演句柄与指定目标不同。")
        current = self.state(True)["active"]
        require(model(ops) == before and current["revision"] == state["revision"] and
                state["dbmod"] == current["dbmod"], "预演改变了图纸。")
        if preview_only:
            return None

        def check(reply):
            self.log("commit", reply)
            data = reply["data"]
            receipt = data["receipt"]
            require(reply["committed"] and not reply["saved"] and data["verified"] and data["changed"] and
                    receipt["plan_id"] == plan["validationId"] and receipt["affected_count"] == expected_count,
                    "提交回执不符。")
            _, after = self.snapshot()
            if dimension is None:
                found = verify_created(before, after, receipt["handles"])
            else:
                found = verify_edited(before, after, side, receipt["handles"])
            self.log("verified", found)
            print(json.dumps(found, ensure_ascii=False), flush=True)

        ref = uuid4().hex
        self.log("pending", {"requestId": ref, "method": method, "target": self.target, "args": args})
        reply = ops.apply(plan["validationId"], request_id=ref, verify=check)
        self.log("confirmed", reply)
        require(reply["ok"] and reply["requestId"] == ref, f"提交未核实，停止操作并查询原编号 {ref}。")
        return ref

    def revert(self, reference, before):
        require(self.state(True)["undoableRequestId"] == reference, "撤销对象已变化。")
        request = make_request("undo", target=self.target, referenceId=reference)
        self.log("undo_request", request)

        def check(reply):
            data = reply["data"]
            require(data["referenceId"] == reference and data["undone"] and data["verified"] and
                    self.snapshot()[1] == before, "一次撤销未完整恢复图元。")

        reply = self.cad.send(request, verify=check)
        self.log("undo", reply)
        require(reply["ok"], "撤销结果待核查，禁止追加撤销。")

    def execute(self, mode, target=None, dimension=None):
        require(mode in ("inspect", "prepare", "preview", "edit", "roundtrip"), "未知模式。")
        require((mode == "roundtrip" and target in FRAMES and dimension is None) or
                (mode in ("preview", "edit") and dimension and target is None) or
                (mode in ("inspect", "prepare") and dimension is None and target is None),
                "roundtrip 须指定 --target left 或 right；preview、edit 须指定 --dimension 标注句柄。")
        ops, rows = self.snapshot()
        matches = candidates(rows)
        self.log("candidates", matches)
        print(json.dumps({"candidates": matches}, ensure_ascii=False), flush=True)
        if mode == "inspect":
            return
        if mode == "prepare":
            self.batch(ops, rows)
            return
        if mode == "roundtrip":
            if not any(near(m["origin"], [f.x, f.y, f.z]) for m in matches for f in FRAMES.values()):
                self.batch(ops, rows)
                ops, rows = self.snapshot()
            dimension = pair(rows)[target]["handles"]["d1"]
        ref = self.batch(ops, rows, dimension=dimension, preview_only=mode == "preview")
        if mode == "roundtrip":
            self.revert(ref, rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("mode", choices=["inspect", "prepare", "preview", "edit", "roundtrip"])
    target = parser.add_mutually_exclusive_group()
    target.add_argument("--target", choices=list(FRAMES))
    target.add_argument("--dimension", help="从 inspect 输出选择 d1 的十六进制句柄")
    args = parser.parse_args()
    require(args.pid > 0 and args.session.strip(), "需有效的 PID 和会话。")
    path = fixture(args.run, args.pid)
    evidence = ROOT / "reports/runs" / f"plain-{args.run}-C-{args.mode}-{uuid4().hex}.jsonl"
    evidence.parent.mkdir(parents=True, exist_ok=True)
    print(evidence, flush=True)
    with evidence.open("x", encoding="utf-8") as output:
        def log(stage, data):
            output.write(json.dumps({"time": time.time(), "stage": stage, "data": data},
                                    ensure_ascii=False, allow_nan=False) + "\n")
            output.flush()
        with Client.connect(pid=args.pid, session_id=args.session) as client:
            PlainCase(client, path, log).execute(args.mode, args.target, args.dimension)
            log("pass", args.mode)
    print("PASS", args.mode)


if __name__ == "__main__":
    main()
