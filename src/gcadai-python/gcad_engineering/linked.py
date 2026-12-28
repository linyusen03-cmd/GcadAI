"""已选设备、抱箍及用地轮廓的受控批次提案。由调用者预检和提交。"""

import math
from decimal import Decimal, ROUND_HALF_UP

from .boundaries import _check, _parts, _plane, _region
from .piles import UNITS
from .register import block_id, grid


def update(entity, **changes):
    return dict(handle=entity["handle"], etag=entity["etag"], set=changes)


def _cells(table, snapshot, row, changes):
    # Mixed batches pin the native query_entities etag. read_table has a
    # different digest and supplies the original strings at zero-based addresses.
    if (snapshot["type"] != "Table" or snapshot["handle"] != table["handle"]
            or snapshot["position"] != table["position"] or not snapshot.get("table_digest")):
        raise ValueError("必须在同一版本读取坐标表和图元快照。")
    values = grid(table)
    edits = [dict(row=row, column=k, before=values[row, k], after=value)
             for k, value in changes.items() if values[row, k] != value]
    if not edits:
        raise ValueError("没有需要修改的表格内容。")
    return update(snapshot, cells=edits)


def relocate(device, outline, label, feeders, table, snapshot, *, frame, row, columns, id_tag,
             destination, tolerance):
    """两列顺序由 frame.axes 确定。属性与块整体移动，指定线端移动，另一端保持。"""
    _check(UNITS[frame.drawing_insunits], tolerance)
    values = grid(table)
    key = block_id(device, id_tag)
    if (set(columns) != {"id", "first", "second"} or len(set(columns.values())) != 3
            or key != values[row, columns["id"]] or label["type"] != "Text" or label["text"] != key
            or outline["type"] != "Polyline" or not outline["closed"] or table["insunits"] != frame.drawing_insunits):
        raise ValueError("坐标表、设备标识、标签或轮廓不匹配。")
    old = frame.wcs([values[row, columns[k]] for k in ("first", "second")])
    origin = device["position"]
    target = frame.wcs(destination)
    if math.dist(old, origin) > tolerance or math.dist(target, origin) <= tolerance:
        raise ValueError("设备与原表坐标偏差超限，或目标与原点过近。")
    delta = [b - a for a, b in zip(origin, target, strict=True)]
    changes = [update(r, delta=delta) for r in (device, outline, label)]
    for line, end in feeders:
        if line["type"] != "Line" or end not in ("start", "end") or math.dist(line[end], origin) > tolerance:
            raise ValueError("需指定接于原设备插点的实际线端。")
        changes.append(update(line, **{end: target}))
    changes.append(_cells(table, snapshot, row, dict(zip((columns["first"], columns["second"]), frame.pair(target)))))
    if len({r["handle"] for r in changes}) != len(changes):
        raise ValueError("关联对象重复。")
    return dict(id=key, origin=origin, destination=target, delta=delta, updates=changes)


def clamp_values(*, width, thickness, radius, legs, density, quantity, decimals):
    """半圆加两直腿，每件按中线展开。尺寸 mm，密度 kg/m³，总质量按未舍入单重累计。"""
    if (type(quantity) is not int or type(decimals) is not int or not 0 <= decimals <= 8
            or not all(type(v) in (int, float) and math.isfinite(v) and v > 0
                       for v in (width, thickness, radius, legs, density, quantity))):
        raise ValueError("需指定正尺寸、单腿长、密度、整数件数和舍入位数。")
    length = math.pi * (radius + thickness / 2) + 2 * legs
    mass = length * width * thickness * density * 1e-9
    def rounded(value):
        return str(Decimal(str(value)).quantize(Decimal(1).scaleb(-decimals), rounding=ROUND_HALF_UP))
    return dict(width=str(width), thickness=str(thickness), quantity=str(quantity), length=rounded(length),
                mass=rounded(mass), subtotal=rounded(mass * quantity))


def clamp_revision(section, outer_arc, dimension, table, snapshot, *, row, columns, key, current, width, thickness,
                   tolerance):
    """水平矩形截面、上半圆外弧及宽度标注。只调整原生尺寸端点，保留自动测量。"""
    _check(UNITS[table["insunits"]], tolerance)
    if (table["insunits"] != 4 or section["type"] != "Polyline" or not section["closed"] or any(section["bulges"])
            or outer_arc["type"] != "Arc" or dimension["type"] != "AlignedDimension"
            or dimension.get("text") not in ("", "<>", None) or dimension["dim_lfac"] != 1):
        raise ValueError("需要毫米图纸、矩形截面、外弧和无覆写的原生线性尺寸。")
    before = clamp_values(**current)
    after = clamp_values(**dict(current, width=width, thickness=thickness))
    if set(columns) != {"id", *before} or len(set(columns.values())) != len(columns):
        raise ValueError("材料表列映射不完整或重复。")
    x, y, z = section["vertices"][0]
    def vertices(w, t):
        return [[x, y, z], [x + w, y, z], [x + w, y + t, z], [x, y + t, z]]
    old = vertices(current["width"], current["thickness"])
    values = grid(table)
    errors = {k: dict(actual=values[row, columns[k]], expected=v) for k, v in dict(id=key, **before).items()
              if values[row, columns[k]] != v}
    if (errors or any(math.dist(a, b) > tolerance for a, b in zip(old, section["vertices"], strict=True))
            or any(math.dist(dimension[k], old[i]) > tolerance for i, k in enumerate(("start", "end")))
            or abs(dimension["measurement"] - current["width"]) > tolerance
            or outer_arc["normal"] != [0, 0, 1] or outer_arc["start_angle"] != 0 or outer_arc["end_angle"] != 180
            or abs(outer_arc["radius"] - current["radius"] - current["thickness"]) > tolerance):
        raise ValueError(f"原截面、标注、弧段或表内数据不匹配 {errors}")
    new = vertices(width, thickness)
    changes = [update(section, vertices=new), update(outer_arc, radius=current["radius"] + thickness),
               update(dimension, start=new[0], end=new[1], dim_line_point=dimension["dim_line_point"]),
               _cells(table, snapshot, row, {columns[k]: v for k, v in after.items()})]
    return dict(id=key, before=before, after=after, updates=changes)


def partition(a, b, *, holes_a, holes_b, layers, unit, area_unit, tolerance, area_tolerance, text_height, decimals):
    """两类区域拆成三类互斥实面，重叠只计一次，面积容差采用输出单位。"""
    _check(unit, tolerance)
    if (set(layers) != {"only_a", "only_b", "both"} or len(set(layers.values())) != 3
            or area_unit not in ("m2", "mm2") or not math.isfinite(area_tolerance) or area_tolerance < 0
            or not math.isfinite(text_height) or text_height <= tolerance or type(decimals) is not int or not 0 <= decimals <= 8):
        raise ValueError("需给出三类图层、面积单位、面积容差、字高及精度。")
    z = _plane([a, b, *holes_a, *holes_b])
    x, y = _region(a, holes_a), _region(b, holes_b)
    scale = (1 if unit + "2" == area_unit else 1e-6 if unit == "mm" else 1e6)
    zones = dict(only_a=x.difference(y), only_b=y.difference(x), both=x.intersection(y))
    pieces = []
    for name, area in zones.items():
        if area.area == 0:
            continue
        shapes = [area] if area.geom_type == "Polygon" else sorted(area.geoms, key=lambda g: g.bounds)
        for shape in shapes:
            style = dict(layer=layers[name])
            part, = _parts(shape, z, style)
            center = shape.representative_point()
            value = part["area"] * scale
            label = dict(type="Text", text=f"{value:.{decimals}f} {area_unit}",
                         alignment="MiddleCenter", height=text_height, position=[center.x, center.y, z], **style)
            pieces.append(dict(zone=name, area=value, holes=part["hole_count"], entities=[*part["entities"], label]))
    total = x.union(y).area * scale
    if abs(sum(r["area"] for r in pieces) - total) > area_tolerance:
        raise ValueError("净分区面积与并集不守恒。")
    return dict(unit=area_unit, a=x.area * scale, b=y.area * scale, overlap=zones["both"].area * scale,
                total=total, pieces=pieces)
