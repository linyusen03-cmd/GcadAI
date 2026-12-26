"""Explicitly scoped movement of the user's existing CAD preselection."""

from __future__ import annotations

import math

from .session import Drawing


def preview_move(
    drawing: Drawing, *, delta: list[float], expected_count: int, expected_insunits: int
) -> dict:
    if type(expected_count) is not int or not 1 <= expected_count <= 10000:
        raise ValueError("请明确指定预计选中数量，范围为 1 至 10000")
    if type(expected_insunits) is not int or drawing.insunits != expected_insunits:
        raise ValueError("图纸单位不符")
    if len(delta) not in {2, 3} or not all(
        type(n) in (float, int) and math.isfinite(n) and abs(n) <= 1e12 for n in delta
    ):
        raise ValueError("移动量需为 WCS 坐标系下的二维或三维有限向量")
    if math.hypot(*delta) < 1e-8:
        raise ValueError("移动量太小")
    stamp, items = drawing.selected(fields=["etag", "layer"])
    if len(items) != expected_count:
        raise ValueError(f"预选数量为 {len(items)}，与预计的 {expected_count} 个不一致")
    if len(delta) == 2:
        delta = [*delta, 0.0]
    changes = [{"handle": r["handle"], "etag": r["etag"], "set": {"delta": delta}} for r in items]
    plan = drawing.validate("update_entities_batch", {"updates": changes})
    return {**plan, "selection_id": stamp, "selection": {
        "count": len(items), "delta": delta, "handles": [r["handle"] for r in items],
        "layers": sorted({r["layer"] for r in items}),
    }}
