"""离线核对样例。只读本目录 demo.xlsx，输出 JSON，不连接图纸。"""

import json
from pathlib import Path
import sys

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / "src/gcadai-python"))

from gcad_engineering.geometry import number_vertices, vertex_csv, support_ownership
from gcad_engineering.ledger import read_ledger, reconcile
from gcad_engineering.piles import delivery, read_locations, reject_duplicates
from gcad_engineering.regions import Outline, RegionIndex


BOOK = HERE / "demo.xlsx"
COLUMNS = dict(sheets=["桩位"], first_row=2, label_column="A", x_column="C", y_column="B",
               z_column="D", slope_deg_column="E", source_unit="m")


def box(key, x0, x1, label=None):
    path = {"path": key, "closed": True, "vertices": [
        [x0, 0, 0], [x1, 0, 0], [x1, 4, 0], [x0, 4, 0],
    ]}
    return Outline.from_path(path, label=label)


def run():
    blank_rows = []
    locations = read_locations(BOOK, drawing_insunits=4, blank_rows=blank_rows, **COLUMNS)
    reject_duplicates(locations, 0.01)
    index = RegionIndex([("W", box("A", 0, 10)), ("E", box("B", 10, 20))], area_tolerance=1e-8)
    classified = [index.classify(box("31", 11, 12, "001")), index.classify(box("32", 9, 11, "002"))]
    ledger = read_ledger(BOOK, sheets=["分区"], first_row=2, id_column="A", class_column="B")
    lines = [
        {"type": "Polyline", "handle": "C1", "vertices": [[2, 7, 4], [3, 9, 4], [7, 9, 4]],
         "bulges": [0, 0, 0], "closed": False},
        {"type": "Polyline2d", "handle": "C2", "vertices": [[7, 9, 4], [10, 15, 4], [10, 20, 4]],
         "bulges": [0, 0, 0], "closed": True},
    ]
    vertices, texts = number_vertices(lines, layer="标识", height=0.25, offset=[0.2, 0.4, 0], rotation_deg=90)
    supports = [{"handle": h, "anchor": p} for h, p in
                (("D1", [3, 9, 4]), ("D2", [7, 9, 4]), ("D3", [7, 9, 7]))]
    return {"piles": {**delivery(locations, drawing_insunits=4), "blank_rows": blank_rows},
            "regions": reconcile(classified, ledger, region_classes={"W": "西区", "E": "东区"}),
            "vertices_csv": vertex_csv(vertices), "text_proposals": texts,
            "supports": support_ownership(lines, supports, tolerance=0.001)}


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(run(), ensure_ascii=False, allow_nan=False, indent=2))
