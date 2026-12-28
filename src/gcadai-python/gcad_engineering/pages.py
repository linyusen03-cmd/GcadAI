"""按图框与图签归页，按指定列和明细行复算跨页小计。"""

from collections import defaultdict
from decimal import Decimal

from shapely.geometry import box

from .boundaries import _check, _shape
from .piles import UNITS, _number
from .register import grid


def review_pages(drawing, *, frames, titles, details, summary, detail_columns, total_columns, unit, tolerance):
    """加工长度乘数量计入小计，示意长度只与无覆盖的原生量测核对。

    details 的每一项指定 table、row、dimension、note、expected_note。
    summary 的每一项指定 table、row。输入的表句柄、说明和尺寸均须在唯一图框内。
    """
    _check(unit, tolerance)
    if (UNITS.get(drawing.insunits) != unit or not details or not summary or not titles or not frames
            or len(set(frames)) != len(frames) or len(titles) != len(frames)):
        raise ValueError("需要同单位的明细、汇总、图框和图签。")
    for cols, required in ((detail_columns, {"id", "cut", "sketch", "quantity"}), (total_columns, {"id", "total"})):
        if set(cols) != required or len(set(cols.values())) != len(cols):
            raise ValueError("明确指定互异的明细和汇总列。")
    tables = {d["table"] for d in [*details, *summary]}
    handles = sorted({*frames, *titles, *tables, *(d["dimension"] for d in details), *(d["note"] for d in details)})
    fields = ["etag", "bounds", "text", "closed", "normal", "vertices", "bulges", "widths", "thickness",
              "measurement", "dim_lfac", "position"]
    items = {r["handle"]: r for r in drawing.entities(handles=handles, fields=fields)}
    outlines = {h: _shape(items[h]) for h in frames}
    if any(g.geom_type != "Polygon" or any(p[2] != 0 for p in items[h]["vertices"]) for h, g in outlines.items()):
        raise ValueError("图框须为零高程直边闭合多段线。")
    owner = {}
    for h in set(handles) - set(frames):
        low, high = items[h]["bounds"]
        if abs(low[2]) > tolerance or abs(high[2]) > tolerance:
            raise ValueError(f"{h} 高程不同。")
        hits = [frame for frame, shape in outlines.items() if shape.covers(box(*low[:2], *high[:2]))]
        if len(hits) != 1:
            raise ValueError(f"{h} 无法唯一归页，候选图框为 {hits}。")
        owner[h] = hits[0]
    pages = {}
    for h in titles:
        title = items[h]
        frame = owner[h]
        if title["type"] != "Text" or not title["text"].strip() or frame in pages:
            raise ValueError("图签必须为非空单行文字且每图框仅一份。")
        pages[frame] = dict(title=title["text"], handle=h, window=list(outlines[frame].bounds))
    if len({p["title"] for p in pages.values()}) != len(pages):
        raise ValueError("图签编号重复。")
    # All reads share the same Drawing binding and if_revision.
    sources = {h: drawing.result("read_table", handle=h) for h in sorted(tables)}
    grids = {h: grid(t) for h, t in sources.items()}
    issues, checks = [], []
    subtotals = defaultdict(Decimal)
    seen = set()

    def read(spec, columns):
        h, r = spec["table"], spec["row"]
        if (h, r) in seen:
            raise ValueError("重复引用同一明细或汇总行。")
        seen.add((h, r))
        values = {name: grids[h][r, k] for name, k in columns.items()}
        if not values["id"].strip():
            raise ValueError("构件编号缺失。")
        return values, dict(page=pages[owner[h]]["title"], table=h, row=r, id=values["id"])

    for spec in details:
        values, loc = read(spec, detail_columns)
        dim, note = (items[spec[k]] for k in ("dimension", "note"))
        if not all(owner[obj["handle"]] == owner[spec["table"]] for obj in (dim, note)):
            raise ValueError("明细行、标注和说明未归属到同一图框。")
        if (dim["type"] not in ("AlignedDimension", "RotatedDimension") or dim.get("text") not in ("", "<>", None)
                or dim.get("dim_lfac") != 1 or note["type"] != "Text"):
            raise ValueError("必须使用无覆写、比例为 1 的原生线性标注和单行说明。")
        cut, sketch, quantity = (_number(values[k], k) for k in ("cut", "sketch", "quantity"))
        if min(cut, sketch, quantity) <= 0 or quantity != int(quantity):
            raise ValueError("加工长度、示意尺寸和数量必须为正，数量必须为整数。")
        if abs(float(sketch) - dim["measurement"]) > tolerance:
            issues.append(dict(**loc, kind="dimension", column=detail_columns["sketch"],
                               expected=dim["measurement"], actual=values["sketch"], handle=dim["handle"]))
        if note["text"] != spec["expected_note"]:
            issues.append(dict(**loc, kind="note", handle=note["handle"], expected=spec["expected_note"], actual=note["text"]))
        subtotals[values["id"]] += cut * quantity
        checks.append(dict(**loc, cut=float(cut), quantity=int(quantity), sketch=float(sketch), measured=dim["measurement"],
                           amount=float(cut * quantity), dimension=dim["handle"], note=note["handle"]))
    remaining = dict(subtotals)
    for spec in summary:
        values, loc = read(spec, total_columns)
        if values["id"] not in remaining:
            raise ValueError("汇总行缺少对应明细或重复计量。")
        expected = remaining.pop(values["id"])
        actual = _number(values["total"], "小计")
        if abs(actual - expected) > Decimal(str(tolerance)):
            issues.append(dict(**loc, kind="subtotal", column=total_columns["total"],
                               expected=float(expected), actual=float(actual)))
    if remaining:
        raise ValueError(f"汇总漏项 {sorted(remaining)}")
    drawing.assert_current()
    return dict(unit=unit, tolerance=tolerance, pages=pages, checks=checks, issues=issues,
                locations={h: dict(page=pages[frame]["title"], bounds=items[h]["bounds"]) for h, frame in owner.items()},
                tables={h: t["etag"] for h, t in sources.items()})
