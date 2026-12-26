"""分区、图块标识与工作簿归属核对。"""

from collections import Counter
from pathlib import Path

from .session import Drawing
from .ledger import read_ledger, reconcile
from .regions import RegionIndex, read_outlines


def regions(
    drawing: Drawing,
    *,
    chord_tolerance: float,
    area_tolerance: float,
    regions: list[dict],
    targets: dict,
    ledger: dict | None = None,
    workbook: Path | None = None,
):
    if not regions or any(set(entry) != {"name", "filter"} for entry in regions):
        raise ValueError("每组区域需指定 name 和 filter")

    def outlines(options):
        return read_outlines(drawing, chord_tolerance=chord_tolerance, **options)

    indexed = []
    for entry in regions:
        polygons = list(outlines(entry["filter"]))
        if not polygons:
            raise ValueError(f"区域 {entry['name']} 没有符合条件的轮廓")
        indexed.extend((entry["name"], poly) for poly in polygons)
    index = RegionIndex(indexed, area_tolerance=area_tolerance)
    records = [index.classify(item) for item in outlines(targets)]
    if not records:
        raise ValueError("未读到目标外框")
    report = {
        "by_status": dict(Counter(row["status"] for row in records)),
        "review_count": sum(r["review"] for r in records),
        "records": records,
        "region_count": len(indexed),
    }
    if ledger is not None:
        if workbook is None:
            raise ValueError("台账核对需单独传入 --workbook")
        options = dict(ledger)
        mapping = options.pop("region_classes")
        report["reconciliation"] = reconcile(
            records, read_ledger(workbook, **options), region_classes=mapping
        )
    elif workbook is not None:
        raise ValueError("使用工作簿时需明确提供 ledger 及区域映射")
    drawing.assert_current()
    return report
