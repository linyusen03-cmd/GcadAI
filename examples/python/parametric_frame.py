"""简化支架的 WCS 毫米几何与只读识别。直接运行仅打印数据，不接入 CAD。"""

from dataclasses import asdict, dataclass, replace
from itertools import product
import json
import math

GROUP_ID = "rack-01"
ROLES = {"p1": "左柱", "p2": "右柱", "b1": "斜梁", "d1": "柱距标注"}
TOL = 1e-6


def require(condition, message):
    if not condition:
        raise ValueError(message)


def number(value):
    return type(value) in (float, int) and abs(value) <= 1e12


def point(value):
    return isinstance(value, (list, tuple)) and len(value) == 3 and all(map(number, value))


def near(a, b):
    return point(a) and point(b) and math.dist(a, b) <= TOL


def relations():
    return [{"from": col, "to": name, "kind": kind} for col in ("p1", "p2")
            for name, kind in (("b1", "supports"), ("d1", "dimensioned_by"))]


@dataclass(frozen=True)
class Frame:
    span: float = 5000
    left_height: float = 2000
    right_height: float = 3000
    x: float = 0
    y: float = 0
    z: float = 0
    offset: float = 500

    def __post_init__(self):
        require(all(map(number, asdict(self).values())) and
                min(self.span, self.left_height, self.right_height, self.offset) > TOL, "尺寸或插入点无效。")

    def parameters(self):
        return {key: {"value": value, "unit": "mm"} for key, value in asdict(self).items()}

    def geometry(self):
        a, b = [self.x, self.y, self.z], [self.x + self.span, self.y, self.z]
        left = [self.x, self.y + self.left_height, self.z]
        right = [b[0], self.y + self.right_height, self.z]
        rows = {"p1": {"start": a, "end": left}, "p2": {"start": b, "end": right},
                "b1": {"start": left.copy(), "end": right.copy()},
                "d1": {"start": a.copy(), "end": b.copy(),
                       "dim_line_point": [self.x + self.span / 2, self.y - self.offset, self.z]}}
        require(all(point(p) for row in rows.values() for p in row.values()), "图元坐标超限。")
        return rows


def create_group(frame=Frame(), *, group_id=GROUP_ID, layer="0", dimension_layer="0", style="ISO-25",
                 dim_scale=None):
    members = []
    for key, shape in frame.geometry().items():
        base = ({"type": "AlignedDimension", "layer": dimension_layer, "dim_style": style}
                if key == "d1" else {"type": "Line", "layer": layer})
        if key == "d1" and dim_scale is not None:
            require(number(dim_scale) and 0 < dim_scale <= 10000, "无效的标注整体比例。")
            base["dim_scale"] = dim_scale
        members.append({"id": key, "role": ROLES[key], "entity": {**base, **shape}})
    return {"group_id": group_id, "parameters": frame.parameters(), "relations": relations(), "members": members}


def read_group(operations, group_id=GROUP_ID):
    group = operations.read("read_group", {"group_id": group_id})["result"]
    require(group["group_id"] == group_id, "组合标识不符。")
    return group


def check_geometry(actual, requested):
    for key in ("type", "layer", "dim_style"):
        if key in requested:
            require(actual.get(key) == requested[key], f"类型或样式不符 {key}。")
    require(near(actual.get("start"), requested["start"]) and
            near(actual.get("end"), requested["end"]), "构件端点不符。")
    if requested["type"] == "AlignedDimension":
        p, q = actual.get("dim_line_point"), requested["dim_line_point"]
        require(point(p) and math.dist(p[1:], q[1:]) <= TOL, "尺寸线偏距或标高不符。")
        require(number(actual.get("measurement")) and
                abs(actual["measurement"] - math.dist(requested["start"], requested["end"])) <= TOL,
                "柱距标注实测值不符。")


def checked_frame(group):
    require(group["schema_version"] == 1 and group["version"] >= 1 and group["insunits"] == 4 and
            group["space"].casefold() == "model" and group["group_etag"], "组版本、单位、空间或摘要不符。")
    params = group["parameters"]
    require(params.keys() == Frame.__dataclass_fields__.keys() and
            all(item["unit"] == "mm" for item in params.values()), "参数名或单位不符。")
    frame = Frame(**{k: v["value"] for k, v in params.items()})
    require(group["relations"] == relations(), "不支持的关系，停止修改。")
    members = group["members"]
    require(len(members) == 4 and {m["id"] for m in members} == ROLES.keys() and
            len({m["handle"] for m in members}) == 4, "成员缺失或重复。")
    geometry = frame.geometry()
    for row in members:
        key, actual = row["id"], row["actual"]
        require(row["role"] == ROLES[key] and actual["handle"] == row["handle"] and
                actual["etag"] == row["etag"], "角色、句柄或图元摘要不符。")
        check_geometry(actual, {**geometry[key], "type": "AlignedDimension" if key == "d1" else "Line"})
    return frame


def update_group(group, **changes):
    frame = replace(checked_frame(group), **changes)
    return {"group_id": group["group_id"], "group_etag": group["group_etag"],
            "parameters": frame.parameters(),
            "updates": [{"id": key, "set": shape} for key, shape in frame.geometry().items()]}


def candidates(rows):
    """按两柱、斜梁和柱距标注的实际几何查找候选，允许直线端点反向。"""
    require(len(rows) <= 1000, "请缩小普通图元识别范围。")
    require(len({r["handle"] for r in rows}) == len(rows), "输入对象重复。")
    columns, beams, dims = [], [], []
    for row in rows:
        if row["type"] not in ("Line", "AlignedDimension") or row.get("visible") is False:
            continue
        a, b = row.get("start"), row.get("end")
        if not point(a) or not point(b) or abs(a[2] - b[2]) > TOL or not row.get("layer"):
            continue
        if row["type"] == "AlignedDimension":
            if row.get("dim_style") and row.get("text", "") in ("", "<>") and point(row.get("dim_line_point")):
                dims.append(row)
        elif abs(a[0] - b[0]) <= TOL and abs(a[1] - b[1]) > TOL:
            bottom, top = sorted((a, b), key=lambda p: p[1])
            columns.append((bottom, top, row))
        elif abs(a[0] - b[0]) > TOL:
            beams.append(row)

    found = []
    for dim in dims:
        left, right = sorted((dim["start"], dim["end"]), key=lambda p: p[0])
        span = right[0] - left[0]
        guide = dim["dim_line_point"]
        if (span <= TOL or abs(left[1] - right[1]) > TOL or abs(guide[2] - left[2]) > TOL or
                guide[1] >= left[1] - TOL or not number(dim.get("measurement")) or
                abs(dim["measurement"] - span) > TOL):
            continue
        supports = [[(top, row) for foot, top, row in columns if near(foot, side)] for side in (left, right)]
        for beam in beams:
            ends = sorted((beam["start"], beam["end"]), key=lambda p: p[0])
            styles = ("layer", "color_index", "linetype", "linetype_scale", "lineweight", "rgb")
            matching = [[row for top, row in side if near(top, end) and
                         all(row.get(k) == beam.get(k) for k in styles)] for side, end in zip(supports, ends)]
            for p1, p2 in product(*matching):
                found.append({"handles": dict(zip(ROLES, (r["handle"] for r in (p1, p2, beam, dim)))),
                              "origin": left, "span_mm": span, "left_height_mm": ends[0][1] - left[1],
                              "right_height_mm": ends[1][1] - right[1], "layer": beam["layer"],
                              "dimension_layer": dim["layer"], "dim_style": dim["dim_style"]})
                require(len(found) <= 256, "候选超过 256 组，请按样式或区域缩小范围。")
    return found


def unique_candidate(rows):
    matches = candidates(rows)
    require(len(matches) == 1, f"识别到 {len(matches)} 组候选，停止修改。")
    return matches[0]


if __name__ == "__main__":
    print(json.dumps(create_group(), ensure_ascii=False, indent=2))
