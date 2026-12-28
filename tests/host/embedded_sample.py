"""Q05 offline synthetic R2007 fixture. Optional new DXF and JSONL, no CAD or OLE activation."""
import argparse
from hashlib import sha256
import importlib.machinery
import importlib.util
from io import BytesIO, StringIO
import json
import os
from pathlib import Path
import struct
import sys
import sysconfig
import zipfile
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
CFB = bytes.fromhex("D0CF11E0A1B11AE1")


def synthetic_package():
    """Create only known XML files in memory, without workbooks on disk."""
    ns = "http://schemas.openxmlformats.org"
    office = ns + "/officeDocument/2006/relationships"
    package = ns + "/package/2006/relationships"
    ss = ns + "/spreadsheetml/2006/main"
    mime = "application/vnd.openxmlformats-officedocument.spreadsheetml."
    stream = BytesIO()
    with zipfile.ZipFile(stream, "w", compression=zipfile.ZIP_STORED) as z:
        def add(name, text):
            z.writestr(zipfile.ZipInfo(name), text.encode("utf-8"))
        add("[Content_Types].xml", f'<Types xmlns="{ns}/package/2006/content-types">'
            '<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>'
            f'<Override PartName="/xl/workbook.xml" ContentType="{mime}sheet.main+xml"/>'
            f'<Override PartName="/xl/worksheets/sheet1.xml" ContentType="{mime}worksheet+xml"/></Types>')
        add("_rels/.rels", f'<Relationships xmlns="{package}"><Relationship Id="rId1" '
            f'Type="{office}/officeDocument" Target="xl/workbook.xml"/></Relationships>')
        add("xl/workbook.xml", f'<workbook xmlns="{ss}" xmlns:r="{office}"><sheets>'
            '<sheet name="试验表" sheetId="1" r:id="rId1"/></sheets></workbook>')
        add("xl/_rels/workbook.xml.rels", f'<Relationships xmlns="{package}"><Relationship Id="rId1" '
            f'Type="{office}/worksheet" Target="worksheets/sheet1.xml"/></Relationships>')
        add("xl/worksheets/sheet1.xml", f'<worksheet xmlns="{ss}"><dimension ref="A1:B2"/><sheetData>'
            '<row r="1"><c r="A1" t="inlineStr"><is><t>型材</t></is></c>'
            '<c r="B1" t="inlineStr"><is><t>数量</t></is></c></row>'
            '<row r="2"><c r="A2" t="inlineStr"><is><t>Q355C</t></is></c>'
            '<c r="B2"><v>17</v></c></row></sheetData>' + " " * 2500 + '</worksheet>')
    return stream.getvalue()


def synthetic_cfb(data):
    """One regular (non-mini) stream in a v3 compound file with one FAT sector."""
    free, end, fat = 0xffffffff, 0xfffffffe, 0xfffffffd
    n = (len(data) + 511) // 512
    assert 4096 <= len(data) and n <= 126
    header = bytearray(512)
    header[:8] = CFB
    struct.pack_into("<5H", header, 24, 0x3e, 3, 0xfffe, 9, 6)
    struct.pack_into("<9I", header, 40, 0, 1, 1, 0, 4096, end, 0, end, 0)
    struct.pack_into("<109I", header, 76, 0, *([free] * 108))
    sectors = struct.pack("<128I", fat, end, *range(3, 2+n), end, *([free] * (126-n)))
    directory = bytearray(512)
    for index, name in enumerate(["Root Entry", "Package"]):
        raw = (name + "\0").encode("utf-16-le")
        offset = index * 128
        directory[offset:offset+len(raw)] = raw
        struct.pack_into("<HBBIII", directory, offset+64, len(raw), 5 if not index else 2,
                         1, free, free, 1 if not index else free)
        struct.pack_into("<IQ", directory, offset+116, end if not index else 2, 0 if not index else len(data))
    return bytes(header) + sectors + bytes(directory) + data.ljust(n * 512, b"\0")


def fixture():
    archive = synthetic_cfb(synthetic_package())
    tags = [(0, "SECTION"), (2, "ENTITIES")]
    for key, x, kind, payload in [("A1", 10, 2, archive), ("A2", 110, 1, b""),
                                  ("A3", 210, 2, b"unsupported"), ("A4", 310, 2, CFB + b"bad")]:
        tags += [(0, "OLE2FRAME"), (5, key), (100, "AcDbEntity"), (8, 0), (100, "AcDbOle2Frame"),
                 (70, 2), (10, x), (20, 70), (30, 0), (11, x+80), (21, 20), (31, 0),
                 (71, kind), (72, 0), (90, len(payload))]
        tags += [(310, payload[i:i+127].hex().upper()) for i in range(0, len(payload), 127)]
        tags += [(1, "OLE")]
    tags += [(0, "ENDSEC"), (0, "EOF")]
    return "".join(f"{code:3d}\n{value}\n" for code, value in tags)


def build():
    import ezdxf
    from ezdxf.entities import factory
    from ezdxf.lldxf.tags import Tags
    from ezdxf.lldxf.types import dxftag
    document = ezdxf.new("R2007", units=4)
    document.layers.new("TEST-OLE")
    entity = factory.new("OLE2FRAME", {"layer": "TEST-OLE"})
    blob = synthetic_cfb(synthetic_package())
    header = [(100, "AcDbOle2Frame"), (70, 2), (3, "Synthetic Package"),
              (10, (10, 70, 0)), (11, (90, 20, 0)), (71, 2), (72, 0), (90, len(blob))]
    parts = [(310, blob[i:i+127]) for i in range(0, len(blob), 127)]
    entity.acdb_ole2frame = Tags(dxftag(code, value) for code, value in header + parts + [(1, "OLE")])
    document.modelspace().add_entity(entity)
    document.modelspace().add_line((0, 0, 0), (100, 0, 0))
    output = StringIO()
    document.write(output)
    return output.getvalue()


class OptionalLibraries:
    @classmethod
    def find_spec(cls, name, path, target=None):
        if path is None and name in {"ezdxf", "numpy", "pyparsing", "typing_extensions", "fontTools",
                                     "olefile", "openpyxl", "et_xmlfile"}:
            return importlib.machinery.PathFinder.find_spec(name, [sysconfig.get_path("purelib")])


def run():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--record", action="store_true", help="Record a new synthetic DXF and a JSONL report")
    args = parser.parse_args()
    if not (sys.flags.isolated and sys.flags.no_site and sys.flags.dont_write_bytecode):
        raise SystemExit("Use -I -S -B -X utf8")
    cache = ROOT / "artifacts/m3-agent-api/q05-cache"
    cache.mkdir(parents=True, exist_ok=True)
    os.chdir(cache)
    for key in ("XDG_CACHE_HOME", "XDG_CONFIG_HOME", "HOME", "USERPROFILE", "TEMP", "TMP"):
        os.environ[key] = str(cache)
    os.environ["EZDXF_DISABLE_C_EXT"] = "1"
    sys.meta_path.append(OptionalLibraries)
    sys.path.insert(0, str(ROOT / "src/gcadai-python"))
    from gcad_engineering.embedded_tables import inspect_dxf_text, inspect_embedded_tables
    import ezdxf
    text = build()
    document = ezdxf.read(StringIO(text))
    audit = document.audit()
    assert not audit.errors and not audit.fixes
    entity, line = document.modelspace()
    assert entity.dxftype() == "OLE2FRAME" and line.dxftype() == "LINE"
    result = inspect_dxf_text(text)
    assert result["count"] == result["readable"] == 1
    row = result["objects"][0]
    assert row["size"] == len(entity.binary_data()) and row["points"] == [[10, 70, 0], [90, 20, 0]]
    assert row["handle"] == entity.dxf.handle and row["layer"] == "TEST-OLE"
    assert [(r["address"], r["value"]) for r in row["cells"]] == [
        ("A1", "型材"), ("B1", "数量"), ("A2", "Q355C"), ("B2", 17)]
    diagnostics = inspect_dxf_text(fixture())
    assert [r["status"] for r in diagnostics["objects"]] == [
        "cells", "external_link", "no_compound_file", "unreadable"]
    assert all(importlib.util.find_spec(name) is None for name in ("win32com", "pythoncom", "comtypes"))
    if args.record:
        for folder in (ROOT / "sandbox", ROOT / "reports/runs"):
            if folder.resolve(strict=True) != folder:
                raise ValueError("Unexpected fixture directory")
        key = "q05-" + uuid4().hex
        folder = ROOT / "sandbox" / key
        folder.mkdir()
        path = folder / "embedded-table.dxf"
        report = ROOT / "reports/runs" / (key + ".jsonl")
        payload = text.encode("utf-8")
        expected_hash = sha256(payload).hexdigest()
        with report.open("x", encoding="utf-8") as evidence:
            def record(stage, data):
                evidence.write(json.dumps({"stage": stage, "data": data}, ensure_ascii=False, allow_nan=False) + "\n")
                evidence.flush()
            record("fixture", {"path": str(path), "bytes": len(payload), "sha256": expected_hash,
                               "format": document.dxfversion, "synthetic": True})
            with path.open("xb") as output:
                output.write(payload)
            independent = ezdxf.readfile(path)
            audit = independent.audit()
            frames = list(independent.modelspace().query("OLE2FRAME"))
            record("independent", {"frames": len(frames), "errors": len(audit.errors), "fixes": len(audit.fixes)})
            assert len(frames) == 1 and not audit.errors and not audit.fixes
            actual = inspect_embedded_tables(path)
            record("inspect_embedded_tables", actual)
            assert actual == dict(result, path=str(path), sha256=expected_hash)
            assert sha256(path.read_bytes()).hexdigest() == expected_hash
            record("diagnostics", diagnostics)
            record("pass", {"unchanged": True, "cells": 4, "ole_activated": False})
        print(path, report, sep="\n")
        return
    print(json.dumps({"bytes": len(text.encode("utf-8")), "audit_errors": len(audit.errors),
                      "audit_fixes": len(audit.fixes), "sample": result, "cases": diagnostics}, ensure_ascii=False))


if __name__ == "__main__":
    run()
