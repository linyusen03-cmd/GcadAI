"""Read-only XLSX extraction and a guarded native CIRCLE import plan."""

from __future__ import annotations

import itertools
import math
from collections import defaultdict
from dataclasses import dataclass
from decimal import Decimal, InvalidOperation
from pathlib import Path

from openpyxl.utils.cell import column_index_from_string

from .session import Drawing
from .workbooks import digest as workbook_digest
from .workbooks import readonly_xlsx

# Scope is deliberately narrow. Survey northing/easting must be mapped explicitly.
METERS = {"mm": Decimal("0.001"), "m": Decimal("1")}
UNITS = {4: "mm", 6: "m"}


@dataclass(frozen=True)
class Location:
    sheet: str
    row: int
    label: str
    x: float
    y: float
    z: float
    slope_deg: float | None
    insunits: int

    @property
    def address(self):
        return f"{self.sheet}!{self.row}"


def _number(value, source: str) -> Decimal:
    if isinstance(value, bool) or value is None or not isinstance(value, (float, int, str, Decimal)):
        raise ValueError(f"{source} 缺值或类型错误")
    try:
        n = Decimal(str(value).strip())
    except InvalidOperation as exc:
        raise ValueError(f"{source} 不是有效坐标，公式请先另存为已核对的数值副本") from exc
    if not n.is_finite() or n.adjusted() > 15 or (n and n.adjusted() < -300):
        raise ValueError(f"{source} 数值非有限或指数超出坐标范围")
    return n


def _blank(value) -> bool:
    return value is None or isinstance(value, str) and not value.strip()


def read_locations(
    path: Path,
    *,
    x_column: str,
    y_column: str,
    label_column: str | None,
    z_column: str | None = None,
    constant_z: float | None = None,
    slope_deg_column: str | None = None,
    first_row: int,
    source_unit: str,
    drawing_insunits: int,
    sheets: list[str] | None = None,
    blank_rows: list[str] | None = None,
) -> list[Location]:
    """Keep incomplete IDs and optionally report skipped empty source rows after verification."""
    if type(drawing_insunits) is not int or source_unit not in METERS or drawing_insunits not in UNITS:
        raise ValueError("只接受明确的 m 或 mm，图纸 INSUNITS 必须为 6 或 4")
    if type(first_row) is not int or not 1 <= first_row <= 1048576:
        raise ValueError("first_row 超出范围")
    if not x_column or not y_column:
        raise ValueError("必须显式指定 X 和 Y 列。")
    if (z_column is None) == (constant_z is None):
        raise ValueError("请明确给出标高列或以来源单位表示的固定标高，且只能指定其一。")
    mapping = {"x": x_column, "y": y_column, "z": z_column, "id": label_column, "slope": slope_deg_column}
    indices = {key: column_index_from_string(col) for key, col in mapping.items() if col is not None}
    cols = list(indices.values())
    if len(set(cols)) != len(cols) or max(cols) > 16384:
        raise ValueError("坐标列和编号列必须是不同的有效 Excel 列")
    path = Path(path)
    scale = METERS[source_unit] / METERS[UNITS[drawing_insunits]]
    result = []
    skipped = []
    signature = workbook_digest(path)
    with readonly_xlsx(path) as book:
        names = book.sheetnames if sheets is None else sheets
        if not names or len(names) != len(set(names)) or set(names) - set(book.sheetnames):
            raise ValueError("工作表不存在、为空或有重复")
        for name in names:
            ws = book[name]
            if sheets is None and ws.sheet_state != "visible":
                raise ValueError(f"存在隐藏工作表 {name}，请显式指定要读取的工作表")
            if not hasattr(ws, "iter_rows"):
                raise ValueError(f"{name} 不是数据工作表")
            # Infer bounds from actual rows, not potentially stale cached Excel dimensions.
            ws.reset_dimensions()
            rows = ws.iter_rows(min_row=first_row, max_col=max(cols), values_only=True)
            for i, row in enumerate(rows, start=first_row):
                values = {key: row[index - 1] for key, index in indices.items()}
                if all(_blank(v) for v in values.values()):
                    if blank_rows is not None:
                        skipped.append(f"{name}!{i}")
                    continue
                label = values.get("id")
                if not _blank(label) and (not isinstance(label, str) or label.startswith("=") or label.strip() != label):
                    raise ValueError(f"{name}!{i} 编号须为文本，请核对前导零、空格或公式")
                coordinates = []
                for key in ("x", "y", "z"):
                    number = _number(values.get(key, constant_z), f"{name}!{mapping[key] or '固定标高'}{i}") * scale
                    if abs(number) > Decimal("1e12"):
                        raise ValueError(f"{name}!{i} 坐标超出范围")
                    coordinates.append(float(number))
                angle = values.get("slope")
                slope = None if _blank(angle) else float(_number(angle, f"{name}!{slope_deg_column}{i}"))
                result.append(Location(name, i, "" if _blank(label) else label, *coordinates, slope, drawing_insunits))
                if len(result) > 50000:
                    raise ValueError("超过单批 50000 行，请拆分工作表")
    if workbook_digest(path) != signature:
        raise ValueError('读取期间工作簿发生变化。')
    if not result:
        raise ValueError("没有有效坐标")
    if blank_rows is not None:
        blank_rows.extend(skipped)
    return result


def reject_duplicates(rows: list[Location], tolerance: float, existing=()):
    """XY support positions, inclusive Euclidean distance in drawing units. No automatic data loss."""
    if type(tolerance) not in (int, float) or not math.isfinite(tolerance) or not 0 <= tolerance <= 1e6:
        raise ValueError("请提供有效的坐标去重容差")
    if tolerance and tolerance < 1e-10:
        raise ValueError("非零容差须至少为 1e-10")
    grid = defaultdict(list)
    size = tolerance or 1
    offsets = tuple(itertools.product([-1, 0, 1], repeat=2)) if tolerance else [(0, 0)]

    def cell(x, y):
        return (math.floor(x / size), math.floor(y / size)) if tolerance else (x, y)

    for x, y, reference in existing:
        grid[cell(x, y)].append((x, y, reference))
    for row in rows:
        i, j = cell(row.x, row.y)
        for di, dj in offsets:
            for x, y, reference in grid.get((i + di, j + dj), ()):
                if math.hypot(x - row.x, y - row.y) <= tolerance:
                    raise ValueError(f"{row.address} 与 {reference} 的 XY 坐标重复或在容差内，未提交")
        grid[(i, j)].append((row.x, row.y, row.address))


def delivery(rows: list[Location], *, drawing_insunits: int) -> dict:
    """交付缺项与重号单列，坡度为带符号角度，缺值不填零。"""
    if not rows or drawing_insunits not in UNITS or any(r.insunits != drawing_insunits for r in rows):
        raise ValueError("交付数据为空或与坐标换算时指定的图纸单位不一致。")
    labels = defaultdict(list)
    for row in rows:
        if row.label:
            labels[row.label].append(row.address)
    return {
        "frame": "WCS", "unit": UNITS[drawing_insunits], "angle_unit": "deg",
        "rows": [vars(row).copy() for row in rows],
        "blank_ids": [r.address for r in rows if not r.label],
        "missing_slopes": [r.address for r in rows if r.slope_deg is None],
        "duplicate_ids": {key: refs for key, refs in labels.items() if len(refs) > 1},
    }


@dataclass(frozen=True)
class PilePlan:
    workbook: Path
    sha256: str
    validation_id: str
    preview: dict
    rows: tuple[Location, ...]
    layer: str
    radius: float

def _circles(rows, layer, radius):
    return [{"type": "Circle", "layer": layer, "center": [r.x, r.y, r.z], "radius": radius} for r in rows]


def preview_piles(drawing: Drawing, workbook: Path, *, layer: str, radius_m: float, tolerance: float, **columns):
    if type(radius_m) not in (int, float) or not math.isfinite(radius_m) or radius_m <= 0:
        raise ValueError("半径必须为正，单位 m。")
    path = Path(workbook).resolve()
    signature = workbook_digest(path)
    rows = read_locations(path, drawing_insunits=drawing.insunits, **columns)
    if workbook_digest(path) != signature:
        raise ValueError("读取期间工作簿发生变化。")
    layers = drawing.result("get_layers", names=[layer])["layers"]
    if len(layers) != 1 or layers[0]["name"] != layer or layers[0]["locked"]:
        raise ValueError("需要明确指定已存在且未锁定的目标图层。")
    existing = drawing.entities(layers=[layer], types=["Circle"], fields=["center"])
    reject_duplicates(rows, tolerance, ((e["center"][0], e["center"][1], e["handle"]) for e in existing))
    radius = float(Decimal(str(radius_m)) / METERS[UNITS[drawing.insunits]])
    items = _circles(rows, layer, radius)
    plan = drawing.validate("create_entities_batch", {"entities": items})
    return PilePlan(path, signature, plan["validationId"], plan["preview"], tuple(rows), layer, radius)


def apply_piles(drawing: Drawing, plan: PilePlan, *, workbook: Path, request_id: str):
    """以原计划和原工作簿提交，原生独立回读通过后才允许 SDK 确认回执。"""
    if Path(workbook).resolve() != plan.workbook or workbook_digest(workbook) != plan.sha256:
        raise ValueError("工作簿路径或摘要发生变化，请停止提交。")

    def verify(reply):
        handles = reply["data"]["receipt"]["handles"]
        if len(handles) != len(plan.rows) or len({h.upper() for h in handles}) != len(handles):
            raise ValueError("提交回执句柄数量或唯一性异常。")
        fresh = drawing.refreshed()
        specs = _circles(plan.rows, plan.layer, plan.radius)
        checks = [{"handle": h, "expect": spec} for h, spec in zip(handles, specs, strict=True)]
        for index in range(0, len(checks), 128):
            batch = checks[index:index + 128]
            result = fresh.result("verify_entities", checks=batch, failures_only=True, tolerance=1e-8)
            if result["ok"] is not True or result["checked"] != len(batch) or result["failed"] != 0:
                raise ValueError(f"桩位独立回读失败，首项差异 {result['results'][:1]}")
        fresh.assert_current()

    return drawing.apply(plan.validation_id, request_id=request_id, verify=verify)
