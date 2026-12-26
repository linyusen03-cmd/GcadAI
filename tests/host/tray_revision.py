"""P07 合成演练。仅在完成 curves 三阶段的同一 Lab C 激活内创建，再修改并撤销一次。"""

import argparse
import hashlib
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from engineering_cases import Drawing, Engineering, ROOT, match, ownership, require, tray_items
from gcad_engineering.geometry import station_points

RUNS = ROOT / "reports/runs"
STYLE = ("layer", "color_index", "linetype", "lineweight", "linetype_scale")


def load_log(name, prefix, stage):
    path = RUNS / name
    require(path.name == name and path.resolve(strict=True).parent == RUNS.resolve()
            and re.fullmatch(re.escape(prefix) + r"[a-f0-9]{32}\.jsonl", name), "仅接受同轮日志文件名")
    records = [json.loads(line) for line in path.read_text(encoding="utf-8").splitlines()]
    require(records[-1]["stage"] == "pass" and records[-1]["data"] == stage, "源案例未通过")
    return records, hashlib.sha256(path.read_bytes()).hexdigest()


def only(records, stage):
    entry, = [r["data"] for r in records if r["stage"] == stage]
    return entry


def final_rows(records):
    return next(row["data"] for row in reversed(records) if row["stage"] == "snapshot")


def specs(samples):
    items = tray_items()
    for item in items.values():
        if item["type"] in samples:
            source = samples[item["type"]]
            item.pop("layer")
            item.pop("color_index", None)
            item["style_from"] = {k: source[k] for k in ("handle", "etag")}
            if item["type"] == "Circle":
                item["radius"] = source["radius"]
    return items


def revision(branch):
    # 支路长 1500，起点保持共用三通。沿新支路里程 1100 取点，并给出双侧 300 横担。
    path = {**branch, "vertices": [[3000, 1000, 100], [4200, 100, 100]]}
    center = station_points(path, [1100])[0]["position"]
    require(match([3880, 340, 100], center), "指定里程不符")
    x, y, z = center
    return {"branch": {"vertices": path["vertices"]}, "support6": {"center": center},
            "arm6": {"start": [x - 180, y - 240, z], "end": [x + 180, y + 240, z]}}


class Tray(Engineering):
    alias = "C"

    def snapshot(self):
        self.state()
        rows = self.ops.refreshed().entities()
        data = {r["handle"]: r for r in rows}
        model = self.lab("status")["model"]
        require(model["path"] == self.path("C") and not model["readOnly"]
                and model["count"] == len(data) == len(rows)
                and set(data) == {v["handle"] for v in model["entities"]}, "独立清单不一致")
        for obj in model["entities"]:
            row = data[obj["handle"]]
            require(obj["layer"] == row["layer"] and match(obj["feature"] or {}, row), "独立几何不一致")
        self.log("snapshot", data)
        return data

    def begin(self, args):
        path = Path(self.path("C"))
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "测试路径异常")
        self.cad.timeout = 90
        self.allowed = set(self.cad.call("capabilities")["testPaths"])
        self.target = self.cad.current(str(path))["active"]["target"].copy()
        self.initial = self.state(True)["active"]
        self.ops = Drawing(self.cad, str(path))
        original, self.origin = load_log(args.baseline, f"curves-{self.run}-create-", "create")
        reply = only(original, "committed")
        rows = final_rows(original)
        require(only(original, "pending")["target"] == self.target and reply["processId"] == self.pid
                and reply["ok"] and reply["committed"] and reply["data"]["verified"] and len(rows) == 5
                and [r["type"] for r in rows] == ["Line", "Line", "Polyline", "Polyline", "Circle"]
                and rows[0]["layer"] == "M2_C" and rows[0]["start"] == [3000, 0, 0]
                and rows[0]["end"] == [3000, 500, 0] and rows[1]["end"] == [80, 0, 0]
                and rows[4]["center"] == [-350, 250, 5] and rows[4]["radius"] == 10, "不是指定 C 基线")
        self.log("source", {"file": args.baseline, "sha256": self.origin})
        for stage in ("vertices", "transform"):
            prefix = f"curves-{self.run}-{stage}-"
            paths = list(RUNS.glob(prefix + "*.jsonl"))
            require(len(paths) == 1, f"{stage} 日志缺失或不唯一")
            evidence, checksum = load_log(paths[0].name, prefix, stage)
            require(only(evidence, "pending")["target"] == self.target and final_rows(evidence) == rows
                    and only(evidence, "undo")["data"]["verified"], f"{stage} 目标或恢复基线不符")
            self.log("source", {"file": paths[0].name, "sha256": checksum})
        self.original = {r["handle"]: r for r in rows}
        self.samples = {"Line": rows[1], "Circle": rows[4]}
        self.before = self.snapshot()
        if not args.created:
            require(self.before == self.original, "需要与 curves 完全一致的五对象基线")
            return
        created, checksum = load_log(args.created, f"tray-{self.run}-create-", "create")
        baseline = only(created, "baseline")
        require(baseline["target"] == self.target and baseline["origin"] == self.origin
                and baseline["rows"] == self.before, "桥架样本不是原激活或对象已变化")
        self.log("source", {"file": args.created, "sha256": checksum})
        self.roles = baseline["roles"]
        self.inspect(self.before, edited=False)

    def inspect(self, rows, edited):
        require(len(rows) == 22 and all(rows[h] == row for h, row in self.original.items())
                and self.roles.keys() == tray_items().keys()
                and set(rows) - self.original.keys() == set(self.roles.values()), "原对象或桥架范围异常")
        items = {key: rows[h] for key, h in self.roles.items()}
        expected = specs(self.samples)
        if edited:
            for key, changes in revision(items["branch"]).items():
                expected[key].update(changes)
        for role, spec in expected.items():
            if spec.pop("style_from", None):
                spec.update({k: self.samples[spec["type"]][k] for k in STYLE})
            require(match(spec, items[role]), f"{role} 样板或几何不符")
        self.log("ownership", ownership(items))

    def create_sample(self):
        payload = {"entities": list(specs(self.samples).values())}
        self.log("create_inputs", payload)
        plan = self.ops.validate("create_entities_batch", payload)

        def check(receipt):
            self.roles = dict(zip(tray_items(), receipt["handles"], strict=True))
            rows = self.snapshot()
            self.inspect(rows, edited=False)
            self.log("baseline", {"target": self.target, "origin": self.origin, "roles": self.roles, "rows": rows})

        self.execute("seed", plan, 17, check, keep=True)

    def edit(self):
        changes = revision(self.before[self.roles["branch"]])
        updates = []
        for role, fields in changes.items():
            h = self.roles[role]
            old = self.before[h]
            self.log("change", {"role": role, "handle": h, "before": {k: old[k] for k in fields}, "after": fields})
            updates.append({"handle": h, "etag": old["etag"], "set": fields})
        self.log("update_inputs", updates)
        plan = self.ops.validate("update_entities_batch", {"updates": updates})

        def check(receipt):
            targets = {u["handle"] for u in updates}
            rows = self.snapshot()
            require(set(receipt["handles"]) == targets and set(rows) == set(self.before)
                    and all(rows[h] == row for h, row in self.before.items() if h not in targets),
                    "非目标变化或回执句柄异常")
            self.inspect(rows, edited=True)

        self.execute("edit", plan, 3, check)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("--baseline", required=True)
    parser.add_argument("--created")
    parser.add_argument("case", choices=("create", "edit"))
    args = parser.parse_args()
    require(re.fullmatch("[A-Za-z0-9_-]{1,64}", args.run) and args.pid > 0
            and re.fullmatch("[a-f0-9]{32}", args.session) and (args.case == "edit") == bool(args.created),
            "实验身份错误，或 edit 未指定 --created")
    out = RUNS / f"tray-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(out, flush=True)
    with out.open("x", encoding="utf-8") as stream:
        test = Tray(args.run, args.pid, args.session, stream)
        with test.cad:
            try:
                test.begin(args)
                test.create_sample() if args.case == "create" else test.edit()
                test.log("pass", args.case)
            except Exception as error:
                test.log("failed", {"message": str(error), "requestId": getattr(error, "request_id", None)})
                raise
    print("PASS", args.case)


if __name__ == "__main__":
    main()
