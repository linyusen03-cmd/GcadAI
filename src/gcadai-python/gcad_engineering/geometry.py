"""工程 WCS 点、路径和编号。坐标一律为当前图纸单位，不按列标题交换轴序。"""

import csv
import io
import math
from itertools import pairwise


def point(xyz):
    if (not isinstance(xyz, (list, tuple)) or len(xyz) != 3 or
            any(type(v) not in (int, float) or not math.isfinite(v) for v in xyz)):
        raise ValueError("需要有限的 WCS 三维点。")
    return list(xyz)


def path_points(row, *, straight=False):
    if row["type"] == "Line":
        points = [point(row["start"]), point(row["end"])]
    elif row["type"] in ("Polyline", "Polyline2d", "Polyline3d"):
        points = [point(v) for v in row["vertices"]]
        if straight and row["type"] != "Polyline3d":
            bulges = row.get("bulges", [])
            if len(bulges) != len(points) or any(bulges):
                raise ValueError(f"{row['handle']} 曲线或缺少凸度，不能按直段处理。")
    else:
        raise ValueError(f"{row['handle']} 不是支持的线段或多段线。")
    if row.get("closed") and points and points[0] != points[-1]:
        points.append(points[0])
    if len(points) < 2 or any(a == b for a, b in pairwise(points)):
        raise ValueError(f"{row['handle']} 顶点不足或含零长段。")
    return points


def centers(rows, *, tolerance):
    """仅接受原生圆及闭合、水平、直边的矩形。不同类型逐行报告。"""
    if not math.isfinite(tolerance) or tolerance < 0:
        raise ValueError("请提供非负的长度容差。")
    result = []
    for index, row in enumerate(rows, 1):
        item = {"row": index, "handle": row["handle"]}
        try:
            if row["type"] == "Circle":
                center = point(row["center"])
            else:
                vertices = path_points(row, straight=True)
                if not row.get("closed") or len(vertices) != 5:
                    raise ValueError("需要四边闭合多段线。")
                a, b, c, d = vertices[:4]
                center = [(x + y) / 2 for x, y in zip(a, c)]
                other = [(x + y) / 2 for x, y in zip(b, d)]
                heights = [p[2] for p in vertices]
                if (max(heights) - min(heights) > tolerance or math.dist(center, other) > tolerance
                        or abs(math.dist(a, c) - math.dist(b, d)) > tolerance
                        or min(math.dist(x, y) for x, y in pairwise(vertices)) <= tolerance):
                    raise ValueError("不满足水平矩形的边长及对角线条件。")
            item.update(x=center[0], y=center[1], z=center[2])
        except (KeyError, ValueError) as exc:
            item["error"] = str(exc)
        result.append(item)
    return result


def number_vertices(rows, *, layer, height, offset, rotation_deg=0):
    """返回原顶点坐标、连续点号和 v2 文本提案。闭合线末尾不重复首点。"""
    dx, dy, dz = point(offset)
    if not math.isfinite(height) or height <= 0 or not math.isfinite(rotation_deg):
        raise ValueError("文字高度须为正，旋转角为有限度数。")
    records, texts = [], []
    for line, row in enumerate(rows, 1):
        vertices = path_points(row)
        if row.get("closed"):
            vertices = vertices[:-1]
        for i, (x, y, z) in enumerate(vertices, 1):
            index = len(records) + 1
            records.append({"line": line, "handle": row["handle"], "vertex": i, "number": index,
                            "x": x, "y": y, "z": z})
            texts.append({"type": "Text", "layer": layer, "position": [x + dx, y + dy, z + dz],
                          "text": f"L{line}-{index}" if i == 1 else str(index),
                          "height": height, "rotation": rotation_deg})
    return records, texts


def vertex_csv(records):
    stream = io.StringIO(newline="")
    writer = csv.DictWriter(stream, fieldnames=["line", "handle", "vertex", "number", "x", "y", "z"])
    writer.writeheader()
    writer.writerows(records)
    return stream.getvalue()


def _distance(p, a, b):
    vector = [y - x for x, y in zip(a, b)]
    scalar = sum((q - x) * v for q, x, v in zip(p, a, vector)) / sum(v * v for v in vector)
    t = min(1, max(0, scalar))
    return math.dist(p, [x + t * v for x, v in zip(a, vector)])


def support_ownership(routes, supports, *, tolerance):
    """沿 WCS 三维直段核对支架锚点，不借助颜色推断归属。"""
    if not math.isfinite(tolerance) or tolerance < 0:
        raise ValueError("请输入图纸单位下非负距离容差。")
    segments = [(r["handle"], list(pairwise(path_points(r, straight=True)))) for r in routes]
    if not segments or len(set(k for k, _ in segments)) != len(segments):
        raise ValueError("需提供至少一条路线且句柄不能重复。")
    report = []
    for row in supports:
        p = point(row["anchor"])
        hits = [key for key, pairs in segments if any(_distance(p, a, b) <= tolerance for a, b in pairs)]
        status = "unique" if len(hits) == 1 else "conflict" if hits else "disconnected"
        report.append({"handle": row["handle"], "status": status, "routes": hits,
                       "original_color": row.get("color_index")})
    return report


def station_points(route, distances):
    """按给定里程在 WCS 三维直段插点，不生成间距或自动补点。"""
    vertices = path_points(route, straight=True)
    lengths = [math.dist(a, b) for a, b in pairwise(vertices)]
    total = sum(lengths)
    results = []
    for station in distances:
        if type(station) not in (int, float) or not math.isfinite(station) or not 0 <= station <= total:
            raise ValueError("指定里程超出路线范围。")
        if results and station <= results[-1]["distance"]:
            raise ValueError("里程需严格递增，不能重复。")
        base = 0
        for index, length in enumerate(lengths):
            if station <= base + length:
                fraction = (station - base) / length
                a, b = vertices[index:index + 2]
                point_at = [x + (y - x) * fraction for x, y in zip(a, b)]
                results.append({"distance": station, "position": point_at})
                break
            base += length
    return results
