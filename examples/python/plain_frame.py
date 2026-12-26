"""普通图元支架。只构造几何和校验清单，不写入任何组合标识或参数记录。"""

from dataclasses import replace
import math

from parametric_frame import Frame, TOL, candidates, check_geometry, near, require

# 固定的合成图夹具，按插入点区分两榀，禁止按查询返回顺序选择。
FRAMES = {"left": Frame(x=10000, y=10000), "right": Frame(x=20000, y=10000)}
SCALE = 50
STYLE = "ISO-25"


def frame_entities(frame):
    return {role: dict(shape, layer="0", **(
        {"type": "AlignedDimension", "dim_style": STYLE, "dim_scale": SCALE}
        if role == "d1" else {"type": "Line"}))
        for role, shape in frame.geometry().items()}


def by_handle(rows):
    entities = {row["handle"]: row for row in rows}
    require(len(entities) == len(rows) and all(entities), "句柄缺失或重复。")
    return entities


def marker(rows):
    matches = [r for r in rows if r["layer"] == "M2_C" and r["type"] == "Line"
               and near(r.get("start"), [3000, 0, 0]) and near(r.get("end"), [3000, 500, 0])]
    require(len(matches) == 1, "C 图的 M2_C 标记线缺失、重复或坐标不符。")
    return matches[0]["handle"]


def create_pair(rows):
    marker(rows)
    require(len(rows) <= 992, "超出单页独立核验范围。")
    for frame in FRAMES.values():
        foot = [frame.x, frame.y, frame.z]
        require(not any(near(row.get(k), foot) for row in rows for k in ("start", "end")),
                "测试插入点已有对象端点，拒绝重复创建。")
    return {"entities": [row for frame in FRAMES.values() for row in frame_entities(frame).values()]}


def _oriented(row, expected, initial):
    """保留原生直线和标注界线的原始端点顺序。"""
    result = expected.copy()
    if near(row["start"], initial["end"]) and near(row["end"], initial["start"]):
        result["start"], result["end"] = result["end"], result["start"]
    return result


def _check(row, expected):
    check_geometry(row, expected)
    require(row.get("etag") and row.get("visible") is True, "需要可见且有有效指纹的图元。")
    if expected["type"] == "AlignedDimension":
        require(row.get("dim_scale") == SCALE and row.get("dim_lfac") == 1 and
                row.get("text") in ("", "<>"), "标注比例、量测因子或自动尺寸文字不符。")


def pair(rows, *, changed=None):
    """从实际端点和样式重新识别，要求两个测试位置各有且仅有一个独立候选。"""
    marker(rows)
    native = by_handle(rows)
    matches = candidates(rows)
    result = {}
    handles = set()
    for side, frame in FRAMES.items():
        if changed == side:
            frame = replace(frame, span=6000)
        here = [m for m in matches if near(m["origin"], [frame.x, frame.y, frame.z])]
        require(len(here) == 1, f"{side} 位置识别到 {len(here)} 组候选，拒绝自动选择。")
        ids = here[0]["handles"]
        require(len(set(ids.values())) == 4 and not handles.intersection(ids.values()), "两榀之间存在共用构件。")
        for key, expected in frame_entities(frame).items():
            actual = native[ids[key]]
            _check(actual, _oriented(actual, expected, expected))
        handles.update(ids.values())
        result[side] = here[0]
    for match in matches:
        require(match in result.values() or handles.isdisjoint(match["handles"].values()),
                "测试支架与其他候选共享构件。")
    return result


def edit(rows, dimension_handle):
    """只改选定一榀的右柱、斜梁、柱距标注。左柱不改。"""
    require(isinstance(dimension_handle, str) and dimension_handle, "请明确指定柱距标注句柄。")
    native = by_handle(rows)
    matches = pair(rows)
    selected = [side for side, group in matches.items() if group["handles"]["d1"] == dimension_handle.upper()]
    require(len(selected) == 1, "指定标注与候选不唯一匹配。")
    side = selected[0]
    old = FRAMES[side].geometry()
    goal = replace(FRAMES[side], span=6000).geometry()
    updates = []
    for key in ("p2", "b1", "d1"):
        row = native[matches[side]["handles"][key]]
        shape = _oriented(row, goal[key], old[key])
        if key == "d1":
            shape["dim_scale"] = SCALE
        updates.append({"handle": row["handle"], "etag": row["etag"], "set": shape})
    return side, {"updates": updates}


def verify_created(before, after, receipt_handles):
    old, new = by_handle(before), by_handle(after)
    require(all(new.get(h) == row for h, row in old.items()), "创建影响了原有图元。")
    matches = pair(after)
    created = {h for match in matches.values() for h in match["handles"].values()}
    require(len(receipt_handles) == 8 and created == new.keys() - old.keys() == set(receipt_handles),
            "新增对象与回执或两榀几何不符。")
    return matches


def verify_edited(before, after, side, receipt_handles):
    old, new = by_handle(before), by_handle(after)
    previous, current = pair(before), pair(after, changed=side)
    require(old.keys() == new.keys() and all(previous[k]["handles"] == current[k]["handles"] for k in FRAMES),
            "编辑过程中新增、替换或丢失了对象。")
    ids = previous[side]["handles"]
    changed = {ids[k] for k in ("p2", "b1", "d1")}
    require(len(receipt_handles) == 3 and set(receipt_handles) == changed, "编辑回执范围不符。")
    require({h for h in old if old[h] != new[h]} == changed, "未选支架、左柱、标记线或其他对象发生变化。")
    for key in ("p2", "b1", "d1"):
        a, b = old[ids[key]], new[ids[key]]
        initial = FRAMES[side]
        requested = frame_entities(replace(initial, span=6000))[key]
        _check(b, _oriented(a, requested, initial.geometry()[key]))
        require(a["etag"] != b["etag"], "改动对象的原始指纹未更新。")
        mutable = {"start", "end", "etag"}
        if key == "d1":
            mutable.update(("measurement", "dim_line_point", "text_position"))
        else:
            mutable.add("length")
            require(abs(math.dist(b["start"], b["end"]) - b["length"]) <= TOL, "直线长度回读不符。")
        require(all(a.get(k) == b.get(k) for k in a.keys() | b.keys() if k not in mutable),
                "目标对象发生未预期的样式或属性变化。")
    return current
