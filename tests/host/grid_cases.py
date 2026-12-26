"""Read-only Lab F rehearsal, not evidence of a live run. Requires F already active."""
import hashlib
import json
import math
from pathlib import Path
import sys
import time

sys.path.insert(0, str(Path(__file__).resolve().parent))
from block_cases import main, near, require


def inspect_grid(lab, mode):
    require(lab.alias == "F" and mode == "inspect", "Only inspect F")
    initial = lab.state()["active"]
    audit = lab.audit()
    # WCS matrix of the UCS with origin (10,20,3), X=+Y and Y=-X.
    expected = [0, -1, 0, 10, 1, 0, 0, 20, 0, 0, 1, 3, 0, 0, 0, 1]
    require(audit["count"] == 10000 and audit["unit"] == "Meters" and near(audit["ucs"], expected),
            "Unexpected grid count, units or UCS. Do not normalize the drawing.")
    layers = lab.read("get_layers", names=["0"])
    require(layers["count"] == 1 and layers["layers"][0]["name"] == "0", "Missing layer 0")
    summary = lab.read("query_entities", summary=True, count_only=True)
    require(summary["count"] == summary["scanned"] == 10000 and summary["by_type"] == {"Line": 10000}
            and summary["by_layer"] == {"0": 10000}, "Type or layer totals")
    length = math.hypot(0.75, 0.25)
    stats = lab.read("query_entities", layers=["0"], types=["Line"],
                     stats={"field": "length", "range": [length - 1e-8, length + 1e-8]})["stats"]
    require(stats["valid"] == 10000 and stats["missing"] == stats["outside"] == 0
            and stats["unit"] == "drawing_units" and near([stats[k] for k in ("min", "max", "mean", "sum")],
                                                         [length, length, length, 10000 * length]), "Length statistics")

    # The Lab hashes {handle,layer,start,end} in native iteration order. All grid coordinates
    # are exact binary fractions. Use compact ASCII JSON and integral coordinates as integers.
    digest = hashlib.sha256()
    handles, grid = set(), {}
    offset, pages = 0, 0
    started = time.perf_counter()
    while True:
        page = lab.read("query_entities", offset=offset, limit=1024, fields=["layer", "start", "end"])
        rows = page["entities"]
        require(page["count"] == 10000 and page["offset"] == offset and len(rows) == min(1024, 10000 - offset),
                "Invalid page")
        for row in rows:
            handle = row["handle"]
            x, y, z = row["start"]
            key = int(x), int(y)
            require(handle not in handles and key not in grid and (x, y) == key and z == 0
                    and 0 <= x < 100 and 0 <= y < 100 and row["type"] == "Line" and row["layer"] == "0"
                    and row["end"] == [x + 0.75, y + 0.25, 0], "Repeated handle, wrong layer or geometry")
            item = {"handle": handle, "layer": "0", "start": [*key, 0], "end": [x + 0.75, y + 0.25, 0]}
            digest.update(json.dumps(item, separators=(",", ":")).encode("ascii"))
            handles.add(handle)
            grid[key] = item
        pages += 1
        offset += len(rows)
        if offset == 10000:
            require(page["next_offset"] is None, "Unexpected continuation")
            break
        require(page["next_offset"] == offset, "Missing or stale continuation")
    lab.log("pagination", {"pages": pages, "count": len(handles), "digest": digest.hexdigest().upper(),
                           "elapsedIncludingChecksAndLog": time.perf_counter() - started})
    require(len(handles) == 10000 and digest.hexdigest().upper() == audit["digest"], "Independent grid digest")
    require(len(audit["samples"]) == 4 and all(grid[tuple(s["start"][:2])] == s for s in audit["samples"]),
            "Independent grid samples")

    window = [10.25, 10.04, 12.50, 12.30]
    for kind, region, keys in (
            ("within", window, [(11, 11), (11, 12)]),
            ("crossing", window, [(x, y) for x in range(10, 13) for y in range(10, 13)]),
            # The bounding box of line (10,10) intersects this corner, its finite segment misses.
            ("crossing", [10.05, 10.20, 10.15, 10.23], [])):
        result = lab.read("query_entities", window=region, window_mode=kind, fields=["handle"])
        require(result["count"] == len(keys) and result["spatial_test"] == "wcs_xy_geometry_" + kind
                and {r["handle"] for r in result["entities"]} == {grid[key]["handle"] for key in keys},
                f"Unexpected {kind} geometry")
    final = lab.state()["active"]
    require(initial["revision"] == final["revision"] and initial["dbmod"] == final["dbmod"]
            and initial["ucs"] == final["ucs"] and lab.audit() == audit, "Read changed F")


if __name__ == "__main__":
    main("F", inspect_grid)
