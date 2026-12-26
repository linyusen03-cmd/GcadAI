"""M2.1 协议 v2 专用测试图示例。支架计算由调用端负责。"""

import argparse
import json
import math
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src" / "gcadai-python"))
from gcadai import Client, GcadError, TransportError, make_request

DWG = ROOT / "sandbox" / "rack-demo.dwg"
RUNS = ROOT / "sandbox" / "runs"
COORDINATES = {"frame": "WCS", "unit": "mm", "angleUnit": "deg"}


def line(name, layer, start, end):
    return {"op": "line", "id": name, "layer": layer, "start": start, "end": end}


def rack(origin, layer, style):
    """Create three lines and a true aligned dimension in the test drawing's current style."""
    x, y = origin
    left, right = [x, y, 0], [x + 5000, y, 0]
    top1, top2 = [x, y + 2000, 0], [x + 5000, y + 3000, 0]
    return [
        line("p1", layer, left, top1),
        line("p2", layer, right, top2),
        line("b1", layer, top1, top2),
        {"id": "d1", "op": "dimAligned", "a": left, "b": right, "linePoint": [x + 2500, y - 500, 0],
         "style": style["name"], "scale": 125 / style["textHeight"], "layer": layer},
    ]


def revise(items, height):
    """Modify only the right column and the inclined beam; preserve the two other handles."""
    if not 0 < height <= 10000:
        raise ValueError("本例柱高范围为 (0, 10000] mm。")
    column, beam = items["p2"], items["b1"]
    if column["end"] != beam["end"] or items["p1"]["end"] != beam["start"]:
        raise ValueError("柱顶与梁端不重合，停止修改。")
    x, y, _ = column["start"]
    top = [x, y + height, 0]
    if top == column["end"]:
        raise ValueError("目标柱高没有变化。")
    return [
        {"id": name, "op": "setLine", "handle": row["handle"], "layer": row["layer"],
         "expectedStart": row["start"], "expectedEnd": row["end"], "start": row["start"], "end": top}
        for name, row in (("p2", column), ("b1", beam))
    ]


def window(items):
    points = [row[k] for row in items.values() for k in ("start", "end", "a", "b", "linePoint") if row.get(k)]
    xs, ys, _ = zip(*points)
    return [min(xs) - 700, min(ys) - 700, max(xs) + 700, max(ys) + 700]


def entities(query):
    if query.get("missingHandles"):
        raise ValueError("目标图元缺失。")
    return {row["handle"]: row for row in query["entities"]}


def compare(expected, observed):
    if set(expected) != set(observed):
        raise ValueError("模型空间实际 Handle 清单与预期不符。")
    for handle, row in expected.items():
        if observed[handle] != row:
            raise ValueError(f"图元 {handle} 与记录不符。请核对图层、坐标和标注。")


def read_record(directory, ref, target):
    if not ref or not re.fullmatch("[a-f0-9]{32}", ref):
        raise ValueError("--source 需要给出同一会话中的成功写入编号。")
    records = [json.loads(line) for line in (directory / f"{ref}.jsonl").read_text(encoding="utf-8").splitlines()]
    if (len(records) != 2 or records[0]["request"]["version"] != 2
            or records[0]["request"]["requestId"] != ref
            or records[0]["request"]["target"] != target or records[1].get("state") != "verified"):
        raise ValueError("记录不完整、目标已变化或写入未通过回读。")
    return records


def append(record, fields):
    record.write(json.dumps(fields, ensure_ascii=False, allow_nan=False) + "\n")
    record.flush()


def execute(client, stage, *, origin=None, height=3600, source=None, apply=False, pick=False,
            directory=RUNS, path=DWG):
    active = client.bind(path)
    if (active.get("writeEnabled") is not True or active["target"]["space"] != "model"
            or active["unit"] != "mm" or active["isReadOnly"] or active["cmdActive"] != 0):
        raise ValueError("支架样例需要空闲、可写的毫米制模型空间。")
    target = active["target"]
    query = client.call("query", target=target)
    before = entities(query)
    if stage in ("smoke", "draw"):
        if before:
            raise ValueError("请先确认专用测试图为空，禁止叠画。")
        layer = next((x for x in query["layers"] if x["current"]), None)
        style = next((x for x in query["dimStyles"] if x["current"]), None)
        if not layer or not style or style["textHeight"] <= 0:
            raise ValueError("未识别出可用的当前图层和标注样式。")
        if pick:
            point = client.call("prompt", target=target, kind="point", timeout=180)["points"][0]
            if len(point) != 3 or point[2] != 0:
                raise ValueError("插入点须在 WCS XY 平面。")
            origin = point[:2]
        if origin is None or not all(math.isfinite(v) for v in origin):
            raise ValueError("需要提供 --origin X Y 或 --pick。")
        operations = rack(origin, layer["name"], style)
        if stage == "smoke":
            operations = operations[:1]
        roles = {}
    else:
        start, end = read_record(directory, source, target)
        if stage == "after-undo":
            compare(start["before"], before)
            return {"matchesBefore": True, "source": source, "modelCount": len(before)}
        compare(end["after"], before)
        roles = end["roles"]
        items = {role: before[h] for role, h in roles.items()}
        if stage == "preview":
            return client.call("preview", target=target, coordinates=COORDINATES,
                               window=window(items), timeout=60)
        if stage == "check":
            return {"matchesAfter": True, "source": source, "modelCount": len(before), "entities": items}
        if stage != "raise" or set(items) != {"p1", "p2", "b1", "d1"}:
            raise ValueError("需要完整的示例支架。")
        operations = revise(items, height)

    fields = {"target": target, "coordinates": COORDINATES, "operations": operations}
    preflight = client.call("validate", **fields)
    if (preflight["revision"] != query["revision"] or preflight["modelCount"] != len(before)
            or preflight["operationCount"] != len(operations)):
        raise ValueError("查询后图纸发生变化，请重新读取。")
    if not apply:
        return {"dryRun": True, "preflight": preflight, "operations": operations}
    request = make_request("apply", request_id=uuid4().hex, validationId=preflight["validationId"], **fields)
    key = request["requestId"]
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / f"{key}.jsonl"
    with path.open("x", encoding="utf-8", newline="\n") as log:
        append(log, {"stage": stage, "before": before, "request": request})
        after = {}

        def verify(reply):
            # Keep the write receipt pending until an independent transaction confirms the drawing.
            predicted = dict(before)
            for op in reply["data"]["results"]:
                roles[op["id"]] = op["handle"]
                predicted[op["handle"]] = op["entity"]
            observed = client.call("verify", target=target, handles=list(predicted))
            after.update(entities(observed))
            compare(predicted, after)
            if observed["modelCount"] != len(after):
                raise ValueError("模型空间出现意外对象。")
            if "d1" in roles:
                d = after[roles["d1"]]
                if (not math.isclose(d["measurement"], 5000, abs_tol=1e-7)
                        or after[roles["p1"]]["end"] != after[roles["b1"]]["start"]
                        or after[roles["p2"]]["end"] != after[roles["b1"]]["end"]):
                    raise ValueError("柱距或柱梁连接复核失败。")

        reply = client.send(request, verify=verify)
        if not reply["ok"]:
            append(log, {"state": "failed", "reply": reply})
            raise GcadError(reply)
        append(log, {"state": "verified", "roles": roles, "after": after, "reply": reply})
    return {"requestId": key, "committed": reply["committed"], "saved": reply["saved"],
            "record": str(path), "roles": roles, "modelCount": len(after)}


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser(description="GcadAI v2 支架试画与回读，仅限获准的项目测试图")
    p.add_argument("--path", type=Path, default=DWG, help="本次受控测试副本的完整路径")
    p.add_argument("stage", choices=["smoke", "draw", "raise", "check", "preview", "after-undo"])
    p.add_argument("--pid", required=True, type=int)
    p.add_argument("--session", required=True)
    p.add_argument("--apply", action="store_true", help="允许提交本次图元操作，默认只预检")
    group = p.add_mutually_exclusive_group()
    group.add_argument("--origin", nargs=2, type=float, metavar=("X", "Y"))
    group.add_argument("--pick", action="store_true", help="使用 CAD 原生点选")
    p.add_argument("--height", type=float, default=3600, help="目标右柱高，单位 mm")
    p.add_argument("--source", help="上一次成功操作的 requestId")
    args = vars(p.parse_args())
    pid, session = args.pop("pid"), args.pop("session")
    try:
        with Client.connect(pid=pid, session_id=session) as client:
            result = execute(client, **args)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0
    except GcadError as exc:
        error = exc.response
    except TransportError as exc:
        error = {"code": "TRANSPORT", "requestId": exc.request_id, "sessionId": exc.session_id,
                 "committed": None, "message": str(exc)}
    except (OSError, ValueError, KeyError) as exc:
        error = {"code": "EXAMPLE_STOPPED", "message": str(exc)}
    print(json.dumps(error, ensure_ascii=False, indent=2))
    return 2


if __name__ == "__main__":
    raise SystemExit(main())
