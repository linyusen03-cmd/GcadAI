"""Count record types only. This never renders, executes or converts a metafile."""
from collections import Counter
from functools import reduce
from operator import xor
from struct import unpack_from


VECTOR = {0x0213: "LINETO", 0x0324: "POLYGON", 0x0325: "POLYLINE", 0x0538: "POLYPOLYGON",
          0x0418: "ELLIPSE", 0x041B: "RECTANGLE", 0x061C: "ROUNDRECT", 0x0817: "ARC",
          0x081A: "PIE", 0x0830: "CHORD"}
TEXT = {0x0521: "TEXTOUT", 0x0A32: "EXTTEXTOUT"}
BITMAP = {0x0922: "BITBLT", 0x0B23: "STRETCHBLT", 0x0D33: "SETDIBTODEV", 0x0940: "DIBBITBLT",
          0x0B41: "DIBSTRETCHBLT", 0x0F43: "STRETCHDIB"}


def inventory(blob):
    if not 24 <= len(blob) <= 32 * 1024 * 1024 or len(blob) % 2:
        raise ValueError("WMF_SIZE")
    offset = 0
    bounds = None
    if blob.startswith(bytes.fromhex("D7CDC69A")):
        if len(blob) < 46 or reduce(xor, unpack_from("<11H", blob)) != 0:
            raise ValueError("WMF_PLACEABLE")
        *bounds, inch = unpack_from("<hhhhH", blob, 6)
        if not inch:
            raise ValueError("WMF_INCH")
        offset = 22
    kind, header, version, length, _, biggest, _ = unpack_from("<HHHIHIH", blob, offset)
    if kind not in (1, 2) or header != 9 or version not in (0x100, 0x300) or length * 2 + offset != len(blob):
        raise ValueError("WMF_HEADER")
    offset += 18
    counts = Counter()
    records = 0
    while offset + 6 <= len(blob):
        words, function = unpack_from("<IH", blob, offset)
        records += 1
        if words < 3 or words > biggest or offset + words * 2 > len(blob) or records > 200000:
            raise ValueError("WMF_RECORD")
        offset += words * 2
        if function == 0:
            if words != 3 or offset != len(blob):
                raise ValueError("WMF_TRAILING")

            def subset(names):
                return {name: counts[k] for k, name in names.items() if k in counts}

            return {"placeableBounds": bounds, "vectors": subset(VECTOR), "text": subset(TEXT),
                    "bitmaps": subset(BITMAP), "functions": {hex(k): n for k, n in counts.items()}}
        counts[function] += 1
    raise ValueError("WMF_EOF")


if __name__ == "__main__":
    from struct import pack
    # An isolated parser example. No file output or native WMF execution.
    record = pack("<IHhh", 5, 0x0213, 20, 10)
    data = pack("<HHHIHIH", 1, 9, 0x300, 17, 0, 5, 0) + record + pack("<IH", 3, 0)
    result = inventory(data)
    assert result["vectors"] == {"LINETO": 1} and not result["text"] and not result["bitmaps"]
    print(result)
