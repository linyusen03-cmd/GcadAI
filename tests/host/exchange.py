"""P10 · 仅在 Lab A 原始空图生成一次合成交换样本，回读、一次 U、导出本地 CSV。"""

import argparse
from collections import Counter
import csv
import hashlib
import io
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from sheet import Sheet, RUNS, Operations, make_request, require


# 排号、端点、模拟桩号、WCS XYZ 毫米、独立地形坡度角。空值与 0° 分开。
SAMPLE = [
    (1, "A", "P-001", [-1280, 3710, 125], "+10"),
    (1, "B", "P-002", [3720, 3710, 385], "0"),
    (2, "A", "P-003", [-750, 8260, 455], ""),
    (2, "B", "P-001", [4350, 8260, 215], "-7.5"),
]


def specs():
    rows = []
    for i in (0, 2):
        start, end = SAMPLE[i][3], SAMPLE[i + 1][3]
        x0, y, _ = start
        x1 = end[0]
        boundary = [[x0, y - 500, 0], [x1, y - 500, 0], [x1, y + 500, 0], [x0, y + 500, 0]]
        rows += [dict(type="Line", start=start, end=end),
                 dict(type="Polyline", vertices=boundary, closed=True)]
    for row, side, code, xyz, angle in SAMPLE:
        x, y, z = xyz
        text = f"ROW={row};END={side};ID={code};Z_MM={z};SLOPE_DEG={angle}"
        rows += [dict(type="Circle", center=xyz, radius=80),
                 dict(type="Text", position=[x + 120, y + 180, z], height=55, text_style="Standard", text=text)]
    return [dict(layer="0", **item) for item in rows]


def extract(items):
    """按回读的文字及空间位置关联，不按回执次序或可重复的编号关联。"""
    def one(kind, predicate):
        matches = [v for v in items if v["type"] == kind and predicate(v)]
        require(len(matches) == 1, f"{kind} 位置匹配缺失或重复")
        return matches[0]

    rows = []
    for text in (r for r in items if r["type"] == "Text"):
        tags = dict(part.split("=", 1) for part in text["text"].split(";"))
        x, y, z = text["position"]
        point = [x - 120, y - 180, z]
        pile = one("Circle", lambda r: r["center"] == point)
        axis = one("Line", lambda r: r[{"A": "start", "B": "end"}[tags["END"]]] == point)
        outline = one("Polyline", lambda r: r["closed"] and r["vertices"][0][:2] == [axis["start"][0], point[1] - 500])
        require(float(tags["Z_MM"]) == pile["center"][2], "文字标高与桩心不一致")
        rows.append(dict(row=int(tags["ROW"]), end=tags["END"], pile_id=tags["ID"],
                         x_mm=pile["center"][0], y_mm=pile["center"][1], z_mm=pile["center"][2],
                         terrain_deg=tags["SLOPE_DEG"], pile_handle=pile["handle"], text_handle=text["handle"],
                         axis_handle=axis["handle"], outline_handle=outline["handle"],
                         boundary_xyz_mm=json.dumps(outline["vertices"], separators=(",", ":")),
                         raw_text=text["text"]))
    rows.sort(key=lambda r: (r["row"], r["end"]))
    counts = Counter(r["pile_id"] for r in rows)
    result = []
    for line, (r, sample) in enumerate(zip(rows, SAMPLE, strict=True), 2):
        require((r["row"], r["end"], r["pile_id"], [r["x_mm"], r["y_mm"], r["z_mm"]], r["terrain_deg"]) == sample,
                f"CSV 第 {line} 行轴序、标高或属性不符")
        result.append(dict(csv_line=line, frame="WCS", **r, duplicate_id=int(counts[r["pile_id"]] > 1),
                           missing_slope=int(r["terrain_deg"] == "")))
    require([r["csv_line"] for r in result if r["duplicate_id"]] == [2, 5]
            and [r["csv_line"] for r in result if r["missing_slope"]] == [4]
            and len({r[k] for r in result for k in ("pile_handle", "text_handle", "axis_handle", "outline_handle")})
            == 12, "明细行号或关联句柄不符")
    return result


def render(rows):
    stream = io.StringIO(newline="")
    writer = csv.DictWriter(stream, fieldnames=list(rows[0]))
    writer.writeheader()
    writer.writerows(rows)
    stream.seek(0)
    require(list(csv.DictReader(stream)) == [{k: str(v) for k, v in row.items()} for row in rows], "CSV 逐列回读不符")
    return stream.getvalue().encode("utf-8-sig")


class Exchange(Sheet):
    alias = "A"

    def run_case(self, output):
        path = Path(self.path("A"))
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "A 图路径异常")
        self.allowed = set(self.cad.call("capabilities")["testPaths"])
        self.target, _ = self.expect("A", empty=True)
        start = self.state(True)["active"]
        require(start["dbmod"] == 0 and not self.snapshot(), "仅接受 DBMOD=0 的原始空白 A 图")
        require("Standard" in self.query("catalog")["text_styles"], "缺少样例文字样式")
        ops = Operations(self.cad, str(path))
        payload = {"entities": specs()}
        self.log("inputs", payload)
        plan = ops.validate("create_entities_batch", payload)
        self.log("preview", plan)
        now = self.state(True)["active"]
        require(plan["preview"]["dry_run"] and not plan["preview"]["committed"]
                and plan["preview"]["affected_count"] == 12 and now["dbmod"] == 0
                and now["revision"] == start["revision"] == plan["revision"] and not self.snapshot(), "预检范围变化")
        ref = uuid4().hex
        self.log("pending", {"requestId": ref, "target": self.target, "validationId": plan["validationId"]})
        records = []

        def verify(reply):
            self.log("committed", reply)
            data = reply["data"]
            receipt = data["receipt"]
            handles = receipt["handles"]
            require(reply["committed"] and not reply["saved"] and data["verified"] and data["changed"]
                    and receipt["plan_id"] == plan["validationId"] and receipt["document_id"] == self.target["documentId"]
                    and len(set(handles)) == len(handles) == receipt["affected_count"] == 12, "提交回执异常")
            actual = self.snapshot()
            require(set(actual) == set(handles), "对象清单不符")
            checks = [{"handle": h, "expect": item} for h, item in zip(handles, specs(), strict=True)]
            native = self.query("verify_entities", checks=checks, failures_only=True)
            require(native["ok"] and native["passed"] == 12 and not native["results"], "回读未通过")
            records.extend(extract(list(actual.values())))
            self.log("exchange_rows", records)
            render(records)

        result = ops.apply(plan["validationId"], request_id=ref, verify=verify)
        self.log("confirmed", result)
        require(result["ok"] and not result.get("replayed") and self.state(True)["undoableRequestId"] == ref,
                f"保留现场，核对原编号 {ref}")
        undo = make_request("undo", target=self.target, referenceId=ref)
        self.log("undo_request", undo)

        def restored(reply):
            self.log("undo", reply)
            data = reply["data"]
            require(data["undone"] and data["verified"] and data["referenceId"] == ref and not self.snapshot(),
                    "单次 U 后模型未恢复空白")
        answer = self.cad.send(undo, verify=restored)
        self.log("undo_confirmed", answer)
        require(answer["ok"] and not answer.get("replayed"), "撤销未确认，禁止重试")
        self.state(True)
        content = render(records)
        with output.open("xb") as file:
            file.write(content)
        require(output.read_bytes() == content, "CSV 文件回读异常")
        self.log("csv", {"path": str(output), "rows": len(records), "sha256": hashlib.sha256(content).hexdigest()})
        print(output, flush=True)


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--run", required=True)
    p.add_argument("--pid", type=int, required=True)
    p.add_argument("--session", required=True)
    args = p.parse_args()
    require(args.pid > 0 and re.fullmatch("[A-Za-z0-9_-]{1,64}", args.run)
            and re.fullmatch("[0-9a-f]{32}", args.session), "需明确指定 Lab 进程和会话")
    log = RUNS / f"exchange-{args.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf8") as stream:
        case = Exchange(args.run, args.pid, args.session, stream)
        with case.cad:
            try:
                case.run_case(log.with_suffix(".csv"))
                case.log("pass", "exchange")
            except Exception as exc:
                case.log("failed", {"message": str(exc), "requestId": getattr(exc, "request_id", None)})
                raise
    print("PASS exchange")


if __name__ == "__main__":
    main()
