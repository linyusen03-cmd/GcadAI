"""同一图纸的水平 WCS 边界。只生成新增图元提案，不提交、不删源对象。

输入来自同一 Drawing.entities() 的完整原生快照。距离使用图纸单位。
直边用 GEOS 做有限几何运算，带凸度的多段线仅支持解析镜像和凸形相切弧偏移。
"""

import math
from itertools import pairwise

from shapely import build_area, polygonize_full, union_all
from shapely.geometry import LineString, Point, Polygon
from shapely.geometry.polygon import orient
from shapely.ops import nearest_points

from .geometry import path_points, point


STYLE = ("layer", "color_index", "linetype", "linetype_scale", "lineweight")


def _check(unit, tolerance):
    if unit not in ("mm", "m") or type(tolerance) not in (float, int) or not math.isfinite(tolerance) or tolerance < 0:
        raise ValueError("需指定图纸单位 mm 或 m 及非负有限的距离容差。")


def _points(row, *, arcs=False):
    if row.get("thickness", 0) or row.get("sampled") or row.get("has_width"):
        raise ValueError("不能按零宽精确边界处理厚度、宽度或弦线采样。")
    if row["type"] == "Point":
        return [point(row["position"])]
    if row["type"] == "Polyline":
        n = len(row["vertices"])
        if (row["normal"] != [0, 0, 1] or len(row["widths"]) != n or any(w != [0, 0] for w in row["widths"])
                or len(row["bulges"]) != n or not all(math.isfinite(b) for b in row["bulges"])):
            raise ValueError("需要 +Z 法向、零宽和完整凸度的多段线。")
    elif row["type"] != "Line":
        raise ValueError("仅支持点、直线和轻量多段线。")
    pts = path_points(row, straight=not arcs)
    if any(p[2] != pts[0][2] for p in pts):
        raise ValueError("不可将非水平路径投影到 XY 平面。")
    return pts


def _shape(row):
    pts = [p[:2] for p in _points(row)]
    if row["type"] == "Point":
        return Point(pts[0])
    shape = Polygon(pts) if row.get("closed") else LineString(pts)
    if not shape.is_valid or not shape.is_simple or shape.is_empty or shape.length == 0:
        raise ValueError(f"{row['handle']} 是无效或自交路径。")
    return shape


def _plane(rows):
    if not rows or len({r["handle"] for r in rows}) != len(rows):
        raise ValueError("需要同图互异的实体句柄。")
    elevations = {_points(row, arcs=True)[0][2] for row in rows}
    if len(elevations) != 1:
        raise ValueError("不能跨高程比较平面边界。")
    return elevations.pop()


def _style(rows):
    styles = [{k: row[k] for k in STYLE} for row in rows]
    if (not styles or any(s != styles[0] for s in styles)
            or any("rgb" in row or row["visible"] is not True for row in rows)):
        raise ValueError("需明确统一原图层、索引色、线型、比例、线宽和可见性。")
    return styles[0]


def _region(shell, holes):
    outer, cuts = _shape(shell), [_shape(h) for h in holes]
    if not isinstance(outer, Polygon) or not all(isinstance(c, Polygon) and outer.contains_properly(c) for c in cuts):
        raise ValueError("孔洞必须是严格在闭合外框内的独立闭合轮廓。")
    region = Polygon(outer.exterior, [c.exterior for c in cuts])
    if not region.is_valid or region.area <= 0:
        raise ValueError("孔洞相交或区域退化。")
    return region


def audit(a, b, *, unit, tolerance, clearance, boundary, holes=()):
    """A 相对 B 的精确关系。闭合多段线按实面比较，另报边线净距。孔洞属于 B。"""
    _check(unit, tolerance)
    if (type(clearance) not in (int, float) or not math.isfinite(clearance) or clearance < 0
            or boundary not in ("include", "exclude")):
        raise ValueError("需指定非负净距和边界归属 include 或 exclude。")
    z = _plane([a, b, *holes])
    x, y = _shape(a), _region(b, holes) if holes else _shape(b)
    if x.equals(y):
        relation = "coincident"
    elif x.touches(y):
        relation = "touch"
    elif y.covers(x):
        relation = "inside"
    elif x.covers(y):
        relation = "contains"
    elif x.overlaps(y):
        relation = "overlap"
    elif x.crosses(y):
        relation = "crossing"
    else:
        relation = "outside"
    left = x.boundary if isinstance(x, Polygon) else x
    right = y.boundary if isinstance(y, Polygon) else y
    gap = x.distance(y)
    edge_gap = left.distance(right)
    common = x.intersection(y)
    result = dict(a=a["handle"], b=b["handle"], holes=[h["handle"] for h in holes], unit=unit,
                  tolerance=tolerance, clearance=clearance, boundary=boundary, relation=relation,
                  distance=gap, boundary_distance=edge_gap, intersects=x.intersects(y),
                  collision=gap <= clearance + tolerance, overlap_area=common.area,
                  shared_edge_length=left.intersection(right).length,
                  closest=[[pt.x, pt.y, z] for pt in nearest_points(x, y)])
    if isinstance(y, Polygon):
        outside = x.difference(y)
        result.update(assigned=y.covers(x) and (boundary == "include" or edge_gap > tolerance),
                      boundary_contact=edge_gap <= tolerance, outside_area=outside.area,
                      outside_length=outside.length if isinstance(x, LineString) else None)
    return result


def _polyline(vertices, z, style, *, closed=True, bulges=None):
    pts = [[x, y, z] for x, y in vertices]
    if len(pts) < 2 or any(a == b for a, b in pairwise(pts)) or closed and pts[0] == pts[-1]:
        raise ValueError("结果含零长边或重复端点。")
    return dict(type="Polyline", vertices=pts, elevation=z, closed=closed,
                bulges=bulges if bulges is not None else [0] * len(pts), **style)


def mirror(row, *, start, end, unit, tolerance):
    """沿指定水平轴作独立镜像，顶点顺序不变，圆弧凸度变号。"""
    _check(unit, tolerance)
    origin, tip = point(start), point(end)
    z = _plane([row])
    length = math.dist(origin, tip)
    if length <= tolerance or origin[2] != z or tip[2] != z or row["type"] == "Point":
        raise ValueError("指定同高程且长度大于容差的镜像轴和非点对象。")
    u, v = ((tip[i] - origin[i]) / length for i in (0, 1))
    vertices = []
    for x, y, _ in _points(row, arcs=True):
        d = (x - origin[0]) * v - (y - origin[1]) * u
        vertices.append([x - 2 * d * v, y + 2 * d * u])
    if row["type"] == "Line":
        return dict(type="Line", start=vertices[0] + [z], end=vertices[1] + [z], **_style([row]))
    return _polyline(vertices[:-1] if row["closed"] else vertices, z, _style([row]),
                     closed=row["closed"], bulges=[-b for b in row["bulges"]])


def _parts(shape, z, style):
    if shape.is_empty or not shape.is_valid or shape.geom_type not in ("Polygon", "MultiPolygon"):
        raise ValueError("无有效闭合结果，拒绝写入。")
    polygons = [shape] if isinstance(shape, Polygon) else sorted(shape.geoms, key=lambda g: g.bounds)
    parts = []
    for poly in polygons:
        poly = orient(poly, sign=1.0)
        loops = [poly.exterior, *poly.interiors]
        entities = [_polyline(list(loop.coords)[:-1], z, style) for loop in loops]
        parts.append(dict(area=poly.area, hole_count=len(loops) - 1, entities=entities))
    return parts


def _arc_offset(row, delta, tolerance):
    # A smooth, single-turn convex chain has parallel straight sides and
    # concentric arcs. Compare both constructions of each joint before use.
    pts = [complex(x, y) for x, y, _ in _points(row, arcs=True)]
    turns = [4 * math.atan(b) for b in row["bulges"]]
    sign = math.copysign(1, sum(turns))
    if (any(sign * angle < 0 or abs(angle) > math.pi for angle in turns)
            or not math.isclose(sum(turns), sign * 2 * math.pi, rel_tol=1e-12)):
        raise ValueError("仅支持凸形闭合、相切且每弧不超过半圆的边界。")
    starts, ends, segments = [], [], 0.0
    for (a, b), bulge, angle in zip(pairwise(pts), row["bulges"], turns, strict=True):
        chord = b - a
        if not bulge:
            shift = -1j * sign * delta * chord / abs(chord)
            starts.append(a + shift)
            ends.append(b + shift)
        else:
            center = (a + b) / 2 + 1j * chord * (1 - bulge ** 2) / (4 * bulge)
            radius = abs(a - center)
            if radius + delta <= tolerance:
                raise ValueError("偏移将使圆弧退化。")
            scale = (radius + delta) / radius
            starts.append(center + (a - center) * scale)
            ends.append(center + (b - center) * scale)
            segments += (angle - math.sin(angle)) * (radius + delta) ** 2 / 2
    if any(abs(starts[i] - ends[i - 1]) > tolerance for i in range(len(starts))):
        raise ValueError("圆弧与相邻边不相切，不能可靠连接。")
    local = [p - starts[0] for p in starts] + [0j]
    area = sign * (segments + sum((a.conjugate() * b).imag for a, b in pairwise(local)) / 2)
    if area <= tolerance ** 2:
        raise ValueError("偏移轮廓退化。")
    entity = _polyline([(p.real, p.imag) for p in starts], row["elevation"], _style([row]), bulges=list(row["bulges"]))
    return dict(area=area, hole_count=0, entities=[entity])


def offset(row, *, direction, distance, unit, tolerance):
    """返回全部候选。直边用斜接角，弧边保留原生凸度。"""
    _check(unit, tolerance)
    if (not row.get("closed") or direction not in ("inward", "outward") or type(distance) not in (int, float)
            or not math.isfinite(distance) or distance <= tolerance):
        raise ValueError("需要闭合边界、明确偏移方向和大于容差的距离。")
    z = _plane([row])
    delta = -distance if direction == "inward" else distance
    if any(row["bulges"]):
        candidates = [_arc_offset(row, delta, tolerance)]
    else:
        source = _shape(row)
        result = source.buffer(delta, join_style="mitre")
        candidates = _parts(result, z, _style([row]))
        inner, outer = (result, source) if delta < 0 else (source, result)
        if not outer.contains_properly(inner) or abs(inner.boundary.distance(outer.boundary) - distance) > tolerance:
            raise ValueError("偏移轮廓方向或最小边距不符合要求。")
    return dict(handle=row["handle"], direction=direction, distance=distance, unit=unit,
                tolerance=tolerance, multiple=len(candidates) > 1, candidates=candidates)


def select_offset(plan, *, index=None):
    candidates = plan["candidates"]
    if index is None and len(candidates) == 1:
        index = 0
    if type(index) is not int or not 0 <= index < len(candidates):
        raise ValueError("必须从完整候选中明确选择偏移轮廓。")
    return candidates[index]["entities"]


def rebuild(rows, *, unit, tolerance, holes=()):
    """闭合面求并，或由完整的直线网络构面。保留嵌套孔洞并拒绝未接合边。"""
    _check(unit, tolerance)
    z = _plane([*rows, *holes])
    shapes = [_shape(r) for r in rows]
    if rows and all(isinstance(s, Polygon) for s in shapes):
        area = union_all(shapes)
    elif rows and all(isinstance(s, LineString) for s in shapes):
        edges = union_all(shapes)
        _, cuts, dangles, invalid = polygonize_full([edges])
        if any(not g.is_empty for g in (cuts, dangles, invalid)):
            raise ValueError("存在未闭合接头、残边或无效环。")
        area = build_area(edges)
    else:
        raise ValueError("需提交同类闭合面或同类直线网络。")
    for row in holes:
        hole = _shape(row)
        if not isinstance(hole, Polygon) or not area.contains_properly(hole):
            raise ValueError("孔洞越界、相交或重复。")
        area = area.difference(hole)
    return _parts(area, z, _style([*rows, *holes]))


def clip(row, shell, *, unit, tolerance, holes=()):
    """保留边界内的全部分段，孔洞内的片段不输出。"""
    _check(unit, tolerance)
    z = _plane([row, shell, *holes])
    line = _shape(row)
    if not isinstance(line, LineString):
        raise ValueError("裁切对象应为直线或开口直边多段线。")
    result = line.intersection(_region(shell, holes))
    if result.is_empty or result.geom_type not in ("LineString", "MultiLineString"):
        raise ValueError("无完整的线段结果。")
    parts = [result] if result.geom_type == "LineString" else list(result.geoms)
    if any(part.length <= tolerance for part in parts):
        raise ValueError("裁切产生退化分段。")
    style = _style([row])
    return [_polyline(part.coords, z, style, closed=False) if len(part.coords) > 2 else
            dict(type="Line", start=[*part.coords[0], z], end=[*part.coords[-1], z], **style) for part in parts]
