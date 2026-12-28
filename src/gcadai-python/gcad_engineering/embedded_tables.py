"""Q05. Offline ASCII DXF entity inspection. No CAD, OLE, Office or link activation."""
from __future__ import annotations

from datetime import date, time, timedelta
from hashlib import sha256
from io import BytesIO, StringIO
import math
from pathlib import Path
from zipfile import ZipFile


def _cells(blob):
    try:
        import olefile
        import openpyxl
    except ImportError as exc:
        return {"status": "missing_reader", "module": exc.name}
    pos = blob.find(olefile.MAGIC)
    if pos < 0:
        return {"status": "no_compound_file"}
    with olefile.OleFileIO(BytesIO(blob[pos:])) as ole:
        if not ole.exists("Package"):
            if ole.exists("Workbook") or ole.exists("Book"):
                return {"status": "unsupported_biff"}
            return {"status": "no_package_stream"}
        if not 0 < ole.get_size("Package") <= 8 * 1024 * 1024:
            return {"status": "package_limit"}
        package = ole.openstream("Package").read()
    with ZipFile(BytesIO(package)) as archive:
        names = archive.namelist()
        if len(names) > 256 or len(set(names)) != len(names) or sum(i.file_size for i in archive.infolist()) > 16 * 1024 * 1024:
            return {"status": "archive_limit"}
        if "xl/workbook.xml" not in names:
            return {"status": "not_a_workbook"}
        for item in archive.infolist():
            name = item.filename.lower()
            if item.flag_bits & 1 or name.endswith(".bin") or name.startswith(("xl/externallinks/", "xl/embeddings/")):
                return {"status": "unsupported_workbook"}
            if name.endswith((".xml", ".rels")):
                xml = archive.read(item).decode("utf-8-sig")
                if "\x00" in xml or "<!DOCTYPE" in xml or "<!ENTITY" in xml:
                    return {"status": "unsupported_xml"}
    book = openpyxl.load_workbook(BytesIO(package), read_only=True, data_only=False, keep_links=False)
    try:
        remaining, chars = 10000, 0
        cells = []
        for sheet in book.worksheets:
            if not sheet.max_row or not sheet.max_column:
                return {"status": "unknown_dimensions"}
            remaining -= sheet.max_row * sheet.max_column
            if remaining < 0:
                return {"status": "cell_limit"}
            for row in sheet.iter_rows(max_row=sheet.max_row, max_col=sheet.max_column):
                for cell in row:
                    value = cell.value
                    if value is None:
                        continue
                    if isinstance(value, (date, time)):
                        value = value.isoformat()
                    if isinstance(value, timedelta):
                        value = str(value)
                    if not isinstance(value, (str, int, float, bool)) or isinstance(value, float) and not math.isfinite(value):
                        return {"status": "unsupported_value"}
                    chars += len(str(value))
                    if chars > 500000:
                        return {"status": "text_limit"}
                    cells.append(dict(sheet=sheet.title, address=cell.coordinate, type=cell.data_type, value=value))
        return {"status": "cells", "cells": cells, "formulas_evaluated": False}
    finally:
        book.close()


def _frame(tags, block):
    data = dict(tags)
    frame = dict(handle=data.get(5), layer=data.get(8), layout=data.get(410), block=block,
                 coordinate_space="block_definition" if block else "entity")
    try:
        start = tags.index((100, "AcDbOle2Frame"))
        body = tags[start+1:]
        raw = dict(body)
        frame["kind"] = int(raw[71])
        points = [[float(raw[i]), float(raw[i+10]), float(raw.get(i+20, 0))] for i in (10, 11)]
        if not all(math.isfinite(v) for point in points for v in point):
            raise ValueError("Non-finite frame")
        frame["points"] = points
        if frame["kind"] != 2:
            return dict(frame, status={1: "external_link", 3: "static"}.get(frame["kind"], "unsupported_type"))
        parts = [value for code, value in body if code == 310]
        if not parts:
            return dict(frame, status="no_data")
        if sum(map(len, parts)) > 16 * 1024 * 1024 or any(len(p) > 254 or len(p) % 2 for p in parts):
            return dict(frame, status="segment_limit")
        payload = bytes.fromhex("".join(parts))
        frame.update(size=len(payload), sha256=sha256(payload).hexdigest())
        if 90 in raw and int(raw[90]) != len(payload):
            return dict(frame, status="length_mismatch")
        return dict(frame, **_cells(payload))
    except (MemoryError, RecursionError):
        raise
    except Exception as exc:
        return dict(frame, status="unreadable", reason=type(exc).__name__)


def inspect_dxf_text(text):
    """Return per-record diagnostics. Block-local points are never claimed to be WCS points."""
    if len(text) > 64 * 1024 * 1024 or "\0" in text:
        raise ValueError("Expected a bounded text DXF")
    lines = iter(StringIO(text))
    section, kind, block, capture = None, None, None, None
    records = []
    finished = False
    total_cells = 0
    for key, value in zip(lines, lines, strict=True):
        key, value = int(key), value.strip()
        if key == 0:
            if capture is not None:
                if len(records) >= 128:
                    raise ValueError("Too many embedded objects")
                record = _frame(capture, block)
                total_cells += len(record.get("cells", []))
                if total_cells > 20000:
                    raise ValueError("Too many embedded cells")
                records.append(record)
                capture = None
            kind = value
            if value == "EOF":
                finished = True
                break
            if value == "ENDSEC":
                section = None
            if value in ("ENDSEC", "ENDBLK"):
                block = None
            if value == "OLE2FRAME" and section in ("ENTITIES", "BLOCKS"):
                capture = []
        elif key == 2 and kind == "SECTION":
            section = value
        elif key == 2 and kind == "BLOCK":
            block = value
        elif capture is not None:
            if len(capture) > 70000:
                raise ValueError("Frame exceeds tag limit")
            capture.append((key, value))
    if not finished:
        raise ValueError("Missing DXF EOF marker")
    return {"objects": records, "count": len(records), "readable": sum(r["status"] == "cells" for r in records)}


def inspect_embedded_tables(path):
    path = Path(path)
    if not path.is_absolute() or str(path).startswith(("\\\\", "//")) or path.suffix.lower() != ".dxf":
        raise ValueError("Expected a local absolute DXF path")
    if path.resolve(strict=True) != path or not path.is_file():
        raise ValueError("Expected a regular DXF file")
    with path.open("rb") as stream:
        data = stream.read(64 * 1024 * 1024 + 1)
    if len(data) > 64 * 1024 * 1024 or data.startswith(b"AutoCAD Binary DXF"):
        raise ValueError("Expected a text DXF no larger than 64 MiB")
    result = inspect_dxf_text(data.decode("utf-8-sig"))
    return dict(result, path=str(path), sha256=sha256(data).hexdigest())
