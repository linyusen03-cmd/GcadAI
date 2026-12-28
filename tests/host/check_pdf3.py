"""Verify published O04 A3 PDFs against the independent two-frame Lab geometry."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

import pymupdf as pdf

ROOT = Path(__file__).resolve().parents[2]
MM = 25.4/72


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def inspect_page(page, row, index, case):
    text = re.sub(r"\s+", "", page.get_text().replace("\u00ad", "-"))
    w, h = [(420, 297), (297, 420)][index]
    title = ["支架横向布置", "支架纵向布置"][index]
    code = "M3-0" + str(index+1)
    require(row["code"] == code and (index == 0) == (row["style"] == "color") and
            abs(page.rect.width * MM-w) < .1 and abs(page.rect.height * MM-h) < .1, "Paper, orientation or style")
    require(code in text and title + "模型" in text and ("布局" in text) == (case != "model")
            and ("M3-02" if not index else "M3-01") not in text, "Blank, clipped or foreign sheet")
    paths = page.get_drawings()
    require(len(paths) == (5 if case == "model" else 9) and not page.get_images(),
            "Expected model frame, two lines, diagonal and circle, plus four paper paths for layouts")
    colors = {tuple(p["color"]) for p in paths if p.get("color")}
    black = (0., 0., 0.)
    require(colors == ({black} if index else {black, (1., 0., 0.), (0., 1., 0.)}), "Incorrect drawing colors")
    # GstarCAD may output the rectangle as four connected segments or as one rect.
    frames = [p["rect"] for p in paths if p.get("color") == black and p["rect"].width > 0
              and p["rect"].height > 0 and abs((p["rect"].width / p["rect"].height) - w/h) < .002]
    require(frames, "No frame with expected aspect ratio")
    outer = max(frames, key=lambda box: box.width)
    fw, fh = outer.width*MM, outer.height*MM
    sx, sy = fw/w, fh/h
    require(outer in page.rect and abs(sx-sy) < .001 and abs(outer.x0+outer.x1-page.rect.width)*MM < 2
            and abs(outer.y0+outer.y1-page.rect.height)*MM < 2, "Cropped or off-center frame")
    if case == "scale":
        require(row["scale"] == 2 and abs(fw-w/2) < .1 and abs(fh-h/2) < .1, "1:2 scale error")
    else:
        require(row["scale"] == "fit" and .85 < sx < 1, "Unexpected fit")
    circles = [p["rect"] for p in paths if any(i[0] == "c" for i in p["items"])]
    diameter = (100 if index else 76) * sx * (1 if case == "model" else .7)
    require(any(abs(box.width * MM - diameter) < .2 and abs(box.height * MM-diameter) < .2 for box in circles),
            "Viewport, circular shape or model scale mismatch")
    return dict(number=index+1, mm=[w, h], code=code, text=text, frame=[fw, fh], colors=sorted(colors),
                projections=len(paths), measured_scale=sx, expected_circle_mm=diameter)


def inspect(source, run):
    rows = [json.loads(line) for line in source.read_text("utf8").splitlines()]
    require(rows[-1]["stage"] == "pass", "File writer did not finish")
    receipt = rows[-1]["data"]
    file = Path(receipt["path"])
    require(file.resolve(strict=True) == file and file.parent == ROOT / "sandbox/m2" / run and file.stat().st_nlink == 1
            and sha256(file.read_bytes()).hexdigest().upper() == receipt["sha256"], "Changed output file")
    case = file.stem.split("-")[1]
    pages = []
    with pdf.open(file) as doc:
        require(not doc.is_repaired and doc.page_count == len(receipt["orders"]) == (1 if case == "single" else 2),
                "Page count or damaged PDF")
        for index, page in enumerate(doc):
            report = inspect_page(page, receipt["orders"][index], index, case)
            view = file.with_suffix(".review-%d.png" % (index+1))
            png = page.get_pixmap(matrix=pdf.Matrix(.78, .78)).tobytes("png")
            if view.exists():
                require(view.read_bytes() == png, "Review raster exists but differs")
            else:
                with view.open("xb") as out:
                    out.write(png)
            report["preview"] = view.relative_to(ROOT).as_posix()
            pages.append(report)
    return dict(file=file.relative_to(ROOT).as_posix(), sha256=receipt["sha256"], case=case,
                proof=source.name, pages=pages)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--case", choices=("model", "paper", "layout", "scale", "single"), required=True)
    args = parser.parse_args()
    require(sys.flags.isolated and re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", args.run), "Use a dedicated run")
    folder = ROOT / "reports/runs"
    source = max(folder.glob(f"pdf3-{args.run}-{args.case}-*.jsonl"), key=lambda x: x.stat().st_mtime_ns)
    report = inspect(source, args.run)
    name = f"printed-{args.run}-{args.case}-{uuid4().hex}.json"
    with (folder / name).open("x", encoding="utf8") as target:
        json.dump(report, target, ensure_ascii=False, allow_nan=False, indent=2)
    print("PASS", name, "frames (mm)", [[round(x, 2) for x in page["frame"]] for page in report["pages"]])


if __name__ == "__main__":
    main()
