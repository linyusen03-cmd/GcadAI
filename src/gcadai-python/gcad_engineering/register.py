"""同图坐标表、区界、文字、设备属性和只读工作簿的交叉核对。"""

from collections import defaultdict
from dataclasses import asdict, dataclass
from decimal import Decimal
import math
from pathlib import Path

from openpyxl.utils.cell import column_index_from_string

from .boundaries import audit
from .geometry import point
from .ledger import _literal
from .piles import METERS, UNITS, _number
from .workbooks import digest, readonly_xlsx


@dataclass(frozen=True)
class SurveyMap:
    """axes 为两列实际先后次序。两个原点都按 WCS 轴顺序给定，分别使用源单位与图纸单位。"""
    axes: str
    source_unit: str
    drawing_insunits: int
    source_origin: tuple
    drawing_origin: tuple

    def __post_init__(self):
        if (self.axes not in ("xy", "yx") or self.source_unit not in METERS or self.drawing_insunits not in UNITS
                or len(self.source_origin) != 2 or len(point(self.drawing_origin)) != 3):
            raise ValueError("需明确 xy 或 yx 两列轴序、m 或 mm 单位及两端原点。")
        for v in self.source_origin:
            _number(v, "来源原点")

    @property
    def scale(self):
        return METERS[self.source_unit] / METERS[UNITS[self.drawing_insunits]]

    def wcs(self, pair):
        lookup = dict(zip(self.axes, pair, strict=True))
        xy = [float((_number(lookup[k], k) - _number(self.source_origin[i], k)) * self.scale +
                    _number(self.drawing_origin[i], k)) for i, k in enumerate("xy")]
        return [*xy, self.drawing_origin[2]]

    def pair(self, xyz):
        if point(xyz)[2] != self.drawing_origin[2]:
            raise ValueError("二维坐标表不支持改变高程。")
        values = {k: (Decimal(str(xyz[i])) - Decimal(str(self.drawing_origin[i]))) / self.scale +
                  _number(self.source_origin[i], k) for i, k in enumerate("xy")}
        return [format(values[k].normalize(), "f") for k in self.axes]


def grid(table):
    """完整表读回，保留零基坐标。"""
    data = {(c["row"], c["column"]): c["text"] for c in table["cells"]}
    if (len(data) != len(table["cells"]) or len(data) != table["rows"] * table["columns"] or
            any(not (0 <= r < table["rows"] and 0 <= k < table["columns"]) for r, k in data)):
        raise ValueError("需要完整、坐标唯一的原生表格。")
    return data


def _index(mapping, excel):
    if set(mapping) != {"id", "first", "second", "pile"}:
        raise ValueError("需映射编号、坐标第一列与第二列、桩型。")
    idx = {name: column_index_from_string(c) - 1 if excel else c for name, c in mapping.items()}
    if len(set(idx.values())) != 4 or not all(type(k) is int and 0 <= k < 16384 for k in idx.values()):
        raise ValueError("列号重复或越界。")
    return idx


def _register(path, sheets, columns, first_row, frame):
    cols = _index(columns, True)
    if not sheets or type(first_row) is not int or not 1 <= first_row <= 1048576:
        raise ValueError("需给出工作表与方阵对应关系和有效起始行。")
    with readonly_xlsx(path) as book:
        for name, zone in sheets.items():
            ws = book[name]
            ws.reset_dimensions()
            for i, row in enumerate(ws.iter_rows(min_row=first_row, max_col=max(cols.values()) + 1,
                                                values_only=True), first_row):
                values = {k: row[v] for k, v in cols.items()}
                if all(v is None for v in values.values()):
                    continue
                source = f"{name}!{i}"
                yield dict(source=source, zone=zone, id=_literal(values["id"], source),
                           position=frame.wcs([values["first"], values["second"]]),
                           pile="" if values["pile"] in ("", None) else _literal(values["pile"], source))


def block_id(row, tag):
    ids = [a["text"] for a in row["attributes"] if a["tag"] == tag]
    if row["type"] != "BlockReference" or len(ids) != 1:
        raise ValueError(f"{row['handle']} 缺少唯一标识属性。")
    return _literal(ids[0], row["handle"])


def reconcile_register(table, blocks, labels, zones, workbook, *, book_map, table_map, sheets, shared,
                       book_columns, table_columns, first_row, cad_rows, id_tag, boundary, tolerance):
    """按明确编号双向查漏。共享只接受指定方阵的相同点位和桩型，近邻绝不自动替代。"""
    if (book_map.drawing_insunits != table_map.drawing_insunits or table_map.drawing_insunits != table["insunits"]
            or not zones or set(sheets.values()) != set(zones) or boundary not in ("include", "exclude")
            or type(tolerance) not in (int, float) or not math.isfinite(tolerance) or tolerance < 0):
        raise ValueError("单位、分区映射、边界规则或容差不完整。")
    path = Path(workbook).resolve(strict=True)
    signature = digest(path)
    ids, text, book, cad = (defaultdict(list) for _ in range(4))
    for item in _register(path, sheets, book_columns, first_row, book_map):
        book[item["id"]].append(item)
    if not book or digest(path) != signature:
        raise ValueError("工作簿为空或读取时发生变化。")
    cols, values = _index(table_columns, False), grid(table)
    cad_rows = list(cad_rows)
    if not cad_rows or len(set(cad_rows)) != len(cad_rows):
        raise ValueError("明确指定互异的 CAD 明细行。")
    for r in cad_rows:
        key = _literal(values[r, cols["id"]], f"CAD {r}")
        pair = [values[r, cols[k]] for k in ("first", "second")]
        cad[key].append(dict(row=r, position=table_map.wcs(pair), pile=values[r, cols["pile"]]))
    for item in blocks:
        ids[block_id(item, id_tag)].append(item)
    for item in labels:
        text[_literal(item["text"], item["handle"])].append(item["handle"])
    records = []
    for key in sorted(set(book) | set(cad) | set(ids) | set(text)):
        entries, rows, matches = book[key], cad[key], ids[key]
        owners = sorted(e["zone"] for e in entries)
        issues = []
        for group, name in ((entries, "workbook"), (rows, "cad"), (matches, "block"), (text[key], "label")):
            if not group:
                issues.append("missing_" + name)
            elif len(group) > 1 and name != "workbook":
                issues.append("duplicate_" + name)
        if len(entries) > 1 and (key not in shared or owners != sorted(shared[key]) or len(set(owners)) != len(owners)):
            issues.append("duplicate_workbook")
        if key in shared and owners != sorted(shared[key]):
            issues.append("incomplete_shared")
        if any(not r["pile"] for r in entries + rows):
            issues.append("blank_pile")
        if len({e["pile"] for e in entries}) > 1:
            issues.append("conflicting_pile")
        evidence = dict(id=key, workbook=entries, cad=rows, labels=text[key],
                        blocks=[m["handle"] for m in matches], issues=issues)
        if len(matches) == 1:
            block = matches[0]
            anchor = block["position"]
            nearby = [b["handle"] for b in blocks if b["handle"] != block["handle"]
                      and math.dist(b["position"], anchor) <= tolerance]
            if nearby:
                issues.append("nearby")
            sample = dict(type="Point", handle=block["handle"], position=anchor)
            hits = sorted(name for name, zone in zones.items() if audit(sample, zone, clearance=0,
                          unit=UNITS[table_map.drawing_insunits], boundary=boundary, tolerance=tolerance)["assigned"])
            if hits != owners:
                issues.append("zone_mismatch")
            gaps = [math.dist(row["position"], anchor) for row in entries + rows]
            if any(d > tolerance for d in gaps):
                issues.append("offset")
            evidence.update(position=anchor, nearby=nearby, owners=hits, distances=gaps)
        if len(rows) == 1 and entries and entries[0]["pile"] != rows[0]["pile"]:
            if not issues:
                evidence["edit"] = dict(row=rows[0]["row"], column=cols["pile"], before=rows[0]["pile"],
                                        after=entries[0]["pile"])
            issues.append("pile_mismatch")
        records.append(evidence)
    return dict(workbook=str(path), sha256=signature, handle=table["handle"], etag=table["etag"],
                mapping=dict(book=asdict(book_map), cad=asdict(table_map), sheets=sheets, shared=shared,
                             book_columns=book_columns, table_columns=table_columns, first_row=first_row,
                             cad_rows=cad_rows, id_tag=id_tag, boundary=boundary, tolerance=tolerance), records=records)


def register_edits(report, *, workbook, selected_rows):
    if Path(workbook).resolve(strict=True) != Path(report["workbook"]) or digest(workbook) != report["sha256"]:
        raise ValueError("工作簿路径或摘要不一致。")
    safe = {r["edit"]["row"]: r["edit"] for r in report["records"] if "edit" in r}
    if not selected_rows or len(set(selected_rows)) != len(selected_rows) or set(selected_rows) - safe.keys():
        raise ValueError("所选行含歧义、重复、未核对或无差异记录。")
    return dict(handle=report["handle"], etag=report["etag"], edits=[safe[r] for r in selected_rows])
