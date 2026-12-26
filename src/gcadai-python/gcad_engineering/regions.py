"""Spatial audit only. No changes to CAD or source tables."""

from __future__ import annotations

import math
from collections import defaultdict
from dataclasses import dataclass

from shapely import STRtree, intersection, is_valid_reason, union_all
from shapely.geometry import Polygon

from .session import Drawing


@dataclass(frozen=True)
class Outline:
    ref: str
    polygon: Polygon
    sampled: bool = False
    z: float = 0.0
    label: str | None = None
    chord_error: float = 0.0

    @classmethod
    def from_path(cls, path: dict, *, z_tolerance: float = 1e-8, label: str | None = None, chord_error=0.0):
        if (
            not math.isfinite(z_tolerance)
            or z_tolerance < 0
            or not math.isfinite(chord_error)
            or chord_error < 0
        ):
            raise ValueError("高程及弦高容差须为非负有限数")
        if path.get("has_width"):
            raise ValueError(f"{path['path']} 存在多段线宽度，中心线不能代表实际外边界")
        if not path["closed"]:
            raise ValueError(f"{path['path']} 不是闭合外框")
        pts = path["vertices"]
        if len(pts) < 3 or not all(len(p) == 3 and all(type(n) in (int, float) and math.isfinite(n) for n in p) for p in pts):
            raise ValueError(f"{path['path']} 顶点不完整")
        z_values = [p[2] for p in pts]
        if max(z_values) - min(z_values) > z_tolerance:
            raise ValueError(f"{path['path']} 不在水平面内，需另行指定投影规则")
        poly = Polygon([p[:2] for p in pts])
        if not poly.is_valid or poly.area <= 0:
            raise ValueError(f"{path['path']} 无效边界 {is_valid_reason(poly)}")
        return cls(
            path["path"],
            poly,
            bool(path.get("sampled")),
            z_values[0],
            label,
            chord_error if path.get("sampled") else 0.0,
        )


def read_outlines(
    drawing: Drawing,
    *,
    target_layers: list[str],
    entity_types: list[str],
    chord_tolerance: float,
    outline_layer: str | None = None,
    block_names: list[str] | None = None,
    id_tag: str | None = None,
):
    filters = {
        "layers": target_layers,
        "types": entity_types,
        "fields": ["geometry", "layer"],
        "chord_tolerance": chord_tolerance,
    }
    if block_names is not None:
        filters["block_names"] = block_names
    if id_tag is not None:
        if not id_tag.strip():
            raise ValueError("标识属性标签不能为空")
        filters["fields"].append("attributes")
    for e in drawing.entities(page_size=64, **filters):
        geometry = e["geometry"]
        if geometry["skipped"]:
            raise ValueError(f"{e['handle']} 含未解析的几何，需复核 {geometry['skipped'][:3]}")
        paths = [
            path
            for path in geometry["paths"]
            if path["closed"] and (outline_layer is None or path["source_layer"] == outline_layer)
        ]
        if len(paths) != 1:
            raise ValueError(f"{e['handle']} 有 {len(paths)} 条候选外框，请指定唯一的外框图层")
        label = None
        if id_tag is not None:
            matches = [a for a in e.get("attributes", []) if a["tag"].casefold() == id_tag.casefold()]
            if len(matches) != 1 or not matches[0]["text"].strip() or matches[0]["multiline"]:
                raise ValueError(f"{e['handle']} 缺少唯一的非空单行标识属性 {id_tag}")
            label = matches[0]["text"]
        yield Outline.from_path(paths[0], label=label, chord_error=chord_tolerance)


class RegionIndex:
    """Top-down XY footprint classification. Do not infer pile types from region names."""

    def __init__(self, regions: list[tuple[str, Outline]], *, area_tolerance: float):
        if not regions or any(not key.strip() for key, _ in regions):
            raise ValueError("请提供有名称的区域")
        if not math.isfinite(area_tolerance) or area_tolerance < 0:
            raise ValueError("面积容差必须是非负有限数，单位为图纸单位的平方")
        if len({item.ref for _, item in regions}) != len(regions):
            raise ValueError("同一外框不能重复定义")
        if any(
            not item.polygon.is_valid
            or item.polygon.is_empty
            or not math.isfinite(item.polygon.area)
            or item.polygon.area <= 0
            for _, item in regions
        ):
            raise ValueError("区域轮廓无效")
        self.regions = tuple(regions)
        self.tol = area_tolerance
        self.tree = STRtree([item.polygon for _, item in regions])
        self.max_error = max(item.chord_error for _, item in regions)

    def classify(self, item: Outline) -> dict:
        poly = item.polygon
        area = poly.area
        if not math.isfinite(area) or not poly.is_valid or area <= 2 * self.tol:
            raise ValueError(f"{item.ref} 外框无效或面积过小，无法使用当前容差")
        parts = defaultdict(list)
        touching = set()
        sampled = item.sampled
        z_mismatch = False
        margin = self.max_error + item.chord_error
        candidates = (
            self.tree.query(poly, predicate="dwithin", distance=margin)
            if margin > 0
            else self.tree.query(poly, predicate="intersects")
        )
        for i in candidates:
            key, region = self.regions[int(i)]
            sampled |= region.sampled
            z_mismatch |= abs(item.z - region.z) > 1e-8
            if margin > 0 and not region.polygon.intersects(poly):
                continue
            if region.polygon.covers(poly):
                parts[key].append(poly)
                if region.polygon.boundary.intersects(poly.boundary):
                    touching.add(key)
                continue
            piece = intersection(poly, region.polygon)
            if piece.area == 0:
                touching.add(key)
            else:
                parts[key].append(piece)
        # Union before thresholding: many small components of the same class may add up.
        coverage = {k: (v[0] if len(v) == 1 else union_all(v)) for k, v in parts.items()}
        coverage = {k: v for k, v in coverage.items() if v.area > self.tol}
        if not coverage:
            covered = overlap = 0.0
        elif len(coverage) == 1:
            covered = next(iter(coverage.values())).area
            overlap = 0.0
        else:
            covered = union_all(list(coverage.values())).area
            # Count actual overlap once, including triple intersections.
            sections = list(coverage.values())
            overlaps = [intersection(a, b) for j, a in enumerate(sections) for b in sections[j + 1 :]]
            overlap = union_all(overlaps).area
        outside = max(0.0, area - covered)
        if overlap > self.tol:
            status = "overlap"
        elif not coverage:
            status = "outside"
        elif len(coverage) == 1 and outside <= self.tol:
            status = "inside"
        else:
            status = "crossing"
        return {
            "ref": item.ref,
            "label": item.label,
            "status": status,
            "area": area,
            "regions": {k: coverage[k].area for k in sorted(coverage)},
            "touches": sorted(touching),
            "outside_area": outside,
            "overlap_area": overlap,
            "sampled": sampled,
            "different_elevation": z_mismatch,
            "review": status != "inside" or sampled or z_mismatch,
        }
