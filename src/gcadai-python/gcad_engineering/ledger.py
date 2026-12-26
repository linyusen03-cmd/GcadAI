"""Exact ID reconciliation between selected native block attributes and a value-only XLSX register."""

from __future__ import annotations

from collections import Counter, defaultdict
from pathlib import Path

from openpyxl.utils.cell import column_index_from_string

from .workbooks import digest, readonly_xlsx


def _literal(value, location):
    if not isinstance(value, str) or not value or value.strip() != value or value.startswith("="):
        raise ValueError(f"{location} 需要无首尾空格的文本。请先核对数字型编号的前导零及公式")
    return value


def read_ledger(
    workbook: Path, *, sheets: list[str], first_row: int, id_column: str, class_column: str
) -> list[dict]:
    if not sheets or not isinstance(sheets, list) or len(sheets) != len(set(sheets)):
        raise ValueError("请明确指定工作表，不能重复")
    if type(first_row) is not int or not 1 <= first_row <= 1048576:
        raise ValueError("起始行越界")
    ids, classes = map(column_index_from_string, [id_column, class_column])
    if ids == classes or max(ids, classes) > 16384:
        raise ValueError("编号列和分类列无效")
    result = []
    signature = digest(workbook)
    with readonly_xlsx(workbook) as book:
        for name in sheets:
            if name not in book.sheetnames or not hasattr(book[name], "iter_rows"):
                raise ValueError(f"工作表 {name} 不存在或不是数据页")
            ws = book[name]
            ws.reset_dimensions()
            for n, row in enumerate(
                ws.iter_rows(min_row=first_row, max_col=max(ids, classes), values_only=True), start=first_row
            ):
                key, value = row[ids - 1], row[classes - 1]
                if key is None and value is None:
                    continue
                addr = f"{name}!{n}"
                result.append({"label": _literal(key, addr), "class": _literal(value, addr), "source": addr})
                if len(result) > 500000:
                    raise ValueError("一次最多核对 500000 条记录")
    if not result or signature != digest(workbook):
        raise ValueError("台账为空或读取期间发生变化")
    return result


def reconcile(classifications: list[dict], ledger: list[dict], *, region_classes: dict[str, str]) -> dict:
    if not classifications or not ledger or not region_classes:
        raise ValueError("需要 CAD 分类、台账和明确的区域对应关系")
    cad = defaultdict(list)
    excel = defaultdict(list)
    for item in classifications:
        cad[_literal(item["label"], item["ref"])].append(item)
    for row in ledger:
        excel[_literal(row["label"], row["source"])].append(row)
    for key, value in region_classes.items():
        _literal(key, "区域")
        _literal(value, "比对分类")
    issues = []
    repeats = []
    counts = Counter()
    for key in sorted(set(cad) | set(excel)):
        drawings = cad.get(key, [])
        entries = excel.get(key, [])
        values = sorted({row["class"] for row in entries})
        if len(entries) > 1 and len(values) == 1:
            repeats.append({"label": key, "class": values[0], "sources": [r["source"] for r in entries]})
        expected = None
        if not drawings:
            status = "missing_cad"
        elif len(drawings) > 1:
            status = "duplicate_cad"
        elif not entries:
            status = "missing_ledger"
        elif len(values) > 1:
            status = "conflicting_ledger"
        elif drawings[0]["review"] or drawings[0]["status"] != "inside" or len(drawings[0]["regions"]) != 1:
            status = "review_geometry"
        else:
            region = next(iter(drawings[0]["regions"]))
            expected = region_classes.get(region)
            status = (
                "unmapped_region" if expected is None else "match" if expected == values[0] else "different"
            )
        counts[status] += 1
        if status != "match":
            issues.append(
                {
                    "label": key,
                    "status": status,
                    "expected": expected,
                    "ledger_classes": values,
                    "cad_refs": [i["ref"] for i in drawings],
                    "sources": [i["source"] for i in entries],
                }
            )
    return {
        "cad_records": len(classifications),
        "ledger_records": len(ledger),
        "unique_cad_ids": len(cad),
        "unique_ledger_ids": len(excel),
        "by_status": dict(counts),
        "issues": issues,
        "repeated_listings": repeats,
        "repeat_extra_rows": sum(len(i["sources"]) - 1 for i in repeats),
        "ok": not issues,
    }
