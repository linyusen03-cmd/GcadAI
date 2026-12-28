"""Compare complete paired measurements only. No live host access."""

import argparse
import json
from pathlib import Path
from statistics import median
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_common import ROOT, require


def load(path, channel):
    require(path.resolve(strict=True).parent == ROOT / "reports/runs", "Use project measurement logs")
    records = [json.loads(line) for line in path.read_text("utf8").splitlines()]
    identity, = [r["data"] for r in records if r["stage"] == "identity"]
    baseline, = [r["data"] for r in records if r["stage"] == "baseline"]
    require(channel == identity["channel"] and not any(r["stage"] == "failed" for r in records),
            "Wrong worker or incomplete measurement")
    group = {}
    for r in records:
        if r["stage"] == "round":
            group.setdefault(r["data"]["mode"], []).append(r["data"])
    require(group and set(group) == {r["data"]["mode"] for r in records if r["stage"] == "pass"},
            "Missing completed group")
    for rows in group.values():
        require([r["index"] for r in rows] == [0, 1, 2, 3], "Need one warmup and three formal rounds")
    args = identity["args"]
    return (identity["binding"], baseline, identity["window"], args["case"], args["size"]), group


def compare(net, com):
    source, a = load(net, "net")
    control, b = load(com, "com")
    require(source == control, "Different host, baseline, binary, field set, window or sample size")
    result = {}
    for mode in sorted(a.keys() & b.keys()):
        values = a[mode] + b[mode]
        require(len({(r["digest"], r["normalized_bytes"], r["count"]) for r in values}) == 1,
                "No speed comparison on different outputs")
        summary = result[mode] = dict(digest=values[0]["digest"], count=values[0]["count"],
                                      normalized_bytes=values[0]["normalized_bytes"])
        for channel, rows in (("net", a[mode][1:]), ("com", b[mode][1:])):
            report = summary[channel] = dict(successes=3, failures=0, peak_host_bytes=max(r["peak_host_bytes"] for r in rows))
            for key in ("elapsed_s", "read_s", "validate_s", "apply_s", "create_s", "undo_s", "cleanup_s",
                        "host_ms", "regen_s", "export_s", "wire_calls", "sent", "received", "property_reads"):
                samples = [r.get(key) for r in rows]
                if any(v is not None for v in samples):
                    report[key] = None if None in samples else dict(median=median(samples), maximum=max(samples))
        summary["com_over_net"] = summary["com"]["elapsed_s"]["median"] / summary["net"]["elapsed_s"]["median"]
    require(result, "No matching measured task")
    return dict(net=net.name, com=com.name, run=source[0]["run"], size=source[-1], result=result,
                timing="Worker wall time through readback, excluding common result hashing, U or explicit cleanup",
                memory="Lifetime process high-water mark. Not incremental allocation.",
                unavailable="COM host time, transport calls and bytes are unavailable. COM property reads count output fields only.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--net", type=Path, required=True)
    parser.add_argument("--com", type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(compare(args.net, args.com), indent=2, ensure_ascii=False, allow_nan=False))
