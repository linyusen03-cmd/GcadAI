"""Shared deterministic fixtures, evidence and Windows identity checks. No CAD imports."""

import argparse
import ctypes as ct
import hashlib
import json
import os
from pathlib import Path
import re
import statistics
import sys
import time
from uuid import uuid4

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
PIN = json.loads((ROOT / "config/host-2026.json").read_text("utf8"))
WINDOW = [15.875, 15.875, 35.875, 24.875]
clock = time.perf_counter


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def digest(path):
    require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Redirected file")
    with path.open("rb") as f:
        return hashlib.file_digest(f, "sha256").hexdigest().upper()


def identity(pid):
    kernel = ct.WinDLL("kernel32", use_last_error=True)
    kernel.OpenProcess.restype = ct.c_void_p
    handle = ct.c_void_p(kernel.OpenProcess(0x410, False, pid))
    require(handle.value, "Cannot inspect process")
    try:
        def session(p):
            value = ct.c_uint()
            require(kernel.ProcessIdToSessionId(p, ct.byref(value)), "Unknown login session")
            return value.value
        require(session(pid) == session(os.getpid()), "Wrong login session")
        times = [ct.c_ulonglong() for _ in range(4)]
        require(kernel.GetProcessTimes(handle, *(ct.byref(v) for v in times)), "Unknown process creation time")
        image = ct.create_unicode_buffer(32768)
        size = ct.c_uint(len(image))
        require(kernel.QueryFullProcessImageNameW(handle, 0, image, ct.byref(size)), "Unknown process image")
        memory = (ct.c_size_t * 12)()
        require(ct.WinDLL("psapi").GetProcessMemoryInfo(handle, ct.byref(memory), ct.sizeof(memory)), "Unknown memory")
        # DWORD cb, DWORD PageFaultCount, SIZE_T PeakWorkingSetSize on x64.
        return times[0].value + 504911232000000000, Path(image.value), memory[1]
    finally:
        kernel.CloseHandle(handle)


def options(channel):
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--alias", choices=["A", "F"], default="A")
    choices = ["read", "lines"]
    if channel == "net":
        choices += ["prepare", "setup-lines", "confirm-view", "fresh-lines"]
    else:
        parser.add_argument("--allow-cleanup", action="store_true")
    parser.add_argument("--case", required=True, choices=choices)
    parser.add_argument("--size", type=int, required=True)
    parser.add_argument("--scope", choices=["both", "full", "window"], default="both")
    args = parser.parse_args()
    require(sys.flags.isolated and sys.flags.dont_write_bytecode and ct.sizeof(ct.c_void_p) == 8, "Use x64 -I -B")
    require(re.fullmatch("m3[A-Za-z0-9_-]{1,46}", args.run) and re.fullmatch("[a-fA-F0-9]{32}", args.session)
            and 0 < args.pid < 2**31, "Explicit M3 PID and session required")
    require(args.size in ((1000, 10000) if args.case.endswith("lines") else (10000, 100000)), "Unsupported size")
    require(args.alias == "A" or args.case in ("read", "prepare") and args.size == 10000, "F is 10k read only")
    if channel == "com":
        require(args.allow_cleanup == (args.case == "lines"), "Explicit cleanup permission only for lines")
    return args


class Trial:
    def __init__(self, channel, args):
        self.args, self.channel = args, channel
        self.base = ROOT / "sandbox/m2" / args.run
        self.path = self.base / args.alias / "同名测试.dwg"
        self.start = json.loads((self.base / "start.json").read_text("utf8"))
        ready = json.loads((self.base / "lab/ready.json").read_text("utf8"))
        ticks, exe, _ = identity(args.pid)
        plugin = self.base / "lab/GcadAI.Plugin.dll"
        require(self.base.resolve(strict=True) == self.base and self.start["run"] == args.run
                and args.pid == self.start["pid"] == ready["pid"] and self.start["start"] == str(ready["startTicks"]) == str(ticks)
                and self.start["controlled"] is True and self.start["version"].startswith("0.3.0-m3.")
                and Path(self.start["drawing"]) == self.base / "A/同名测试.dwg"
                and exe.name.lower() == "gcad.exe" and digest(exe) == PIN["sha256"]["gcad.exe"]
                and Path(self.start["plugin"]) == plugin and digest(plugin) == self.start["sha"], "Lab identity mismatch")
        client, = (self.base / "clients").glob("*/gcadai.exe")
        self.client = client.parent
        require(client.resolve(strict=True) == client, "Redirected client")
        self.dll = self.start["sha"]
        self.template = PIN["template"]["sha256"]
        self.hash = (self.template if args.alias == "A" else
                     Path(str(self.path)+".sha256").read_text("ascii").strip().upper())
        require(digest(self.path) == self.hash and digest(self.base / "A/同名测试.dwg") == self.template, "Changed DWG")
        self.layer = "M36_BENCH_" + args.run
        purpose = "lines" if args.case.endswith("lines") else "grid"+str(args.size)
        self.ticket = self.base / f"benchmark-{args.alias}-{purpose}.json"
        self.confirmation = self.ticket.with_suffix(".confirmed.json")
        self.binding = dict(path=str(self.path), pid=args.pid, start=ticks, session=args.session, run=args.run,
                            alias=args.alias, sha256=self.hash, binary=self.dll, purpose=purpose, layer=self.layer)
        name = f"bench-{args.run}-{channel}-{args.case}-{args.size}-{uuid4().hex}.jsonl"
        self.report = ROOT / "reports/runs" / name
        print(self.report, flush=True)
        self.log("identity", dict(channel=channel, args=vars(args), binding=self.binding, version=self.start["version"],
                                  interpreter=sys.executable, window=WINDOW))

    def log(self, stage, data):
        with self.report.open("a", encoding="utf8") as out:
            print(json.dumps(dict(stage=stage, data=data, utc=time.time()), ensure_ascii=False, allow_nan=False), file=out)

    def verify(self):
        ticks, _, peak = identity(self.args.pid)
        require(ticks == self.binding["start"] and digest(self.path) == self.hash, "Host or DWG changed")
        return peak

    def load(self):
        require(self.ticket.resolve(strict=True) == self.ticket and self.ticket.stat().st_nlink == 1, "Bad baseline")
        saved = json.loads(self.ticket.read_text("utf8"))
        require(saved["binding"] == self.binding, "Not prepared in this session")
        if self.args.case == "read" and self.args.size >= 10000 and "window" in saved["evidence"] and self.confirmation.exists():
            require(self.confirmation.resolve(strict=True) == self.confirmation and self.confirmation.stat().st_nlink == 1,
                    "Redirected confirmation")
            updated = json.loads(self.confirmation.read_text("utf8"))
            evidence = saved["evidence"]
            require(updated["binding"] == self.binding and updated["prior_sha"] == digest(self.ticket)
                    and evidence["dbmod"] ^ updated["dbmod"] in (4, 16, 20)
                    and all(evidence[k] == updated[k] for k in ("full", "window")), "Invalid grid confirmation")
            saved["confirmation"] = updated
            evidence["dbmod"] = updated["dbmod"]
        self.log("baseline", saved)
        return saved["evidence"]

    def issue(self, evidence):
        self.verify()
        with self.ticket.open("x", encoding="utf8") as f:
            json.dump(dict(binding=self.binding, evidence=evidence), f)
        self.log("prepared", evidence)

    def measure(self, fn):
        modes = [self.args.scope] if self.args.scope != "both" else ["full", "window"]
        for mode in (["lines"] if self.args.case in ("lines", "fresh-lines") else modes):
            samples = []
            for index in range(4):
                self.log("begin", dict(mode=mode, index=index))
                try:
                    result = fn(mode)
                    result.update(mode=mode, index=index, peak_host_bytes=self.verify())
                except Exception as exc:
                    self.log("failed", dict(mode=mode, index=index, error=str(exc), completed=len(samples)))
                    raise
                self.log("round", result)
                print(mode, index, result["count"], round(result["elapsed_s"], 3), flush=True)
                if index:
                    samples.append(result)
            times = [r["elapsed_s"] for r in samples]
            require(len({r["digest"] for r in samples}) == 1, "Result changed across rounds")
            self.log("pass", dict(mode=mode, median_s=statistics.median(times), slowest_s=max(times),
                                  successes=len(samples), failures=0, digest=samples[0]["digest"]))


def grid_point(i, alias):
    if alias == "F":
        x, y = i % 100, i // 100
        return (x, y, 0), (x+.75, y+.25, 0)
    x, y = (i % 500) / 2, (i // 500) / 2 + 10
    return (x, y, 0), (x+.25, y+.125, 0)


def grid(n, alias, mode):
    for i in range(n):
        a, b = grid_point(i, alias)
        if mode == "full" or WINDOW[0] <= a[0] <= b[0] <= WINDOW[2] and WINDOW[1] <= a[1] <= b[1] <= WINDOW[3]:
            yield ("Line", "0", a, b)


def specs(n, layer):
    for i in range(n):
        x, y = 100 * (i % 100), 3000 + 50 * (i // 100)
        yield dict(type="Line", layer=layer, start=[x, y, 0], end=[x+60, y, 0])
        yield dict(type="Text", layer=layer, text=f"T{i:05d}", text_style="Standard", position=[x, y+5, 0], height=5)


def values(row, styles):
    if row["type"] == "Line":
        geometry = ("Line", row["layer"], tuple(row["start"]), tuple(row["end"]))
    else:
        require(row["type"] == "Text", "Unexpected type")
        geometry = ("Text", row["layer"], tuple(row["position"]), row["height"], row["text"], row["text_style"])
    if not styles:
        return geometry
    return (*geometry, row["color_index"], row["linetype"].lower(), row["linetype_scale"], row["lineweight"])


def expected(n, layer):
    return [(*values(item, False), 256, "bylayer", 1, -1) for item in specs(n, layer)]


def fingerprint(rows, target, *, handles):
    require(len(rows) == len(target) and all(re.fullmatch("[1-9A-F][0-9A-F]*", h) for h in rows), "Handle or count mismatch")
    require(sorted(rows.values()) == sorted(target), "Geometry or style mismatch")
    # Same scalar representation for integral COM doubles and .NET integers.
    data = sorted(rows.items()) if handles else sorted(rows.values())
    def normalize(v):
        if isinstance(v, tuple):
            return [normalize(item) for item in v]
        return int(v) if type(v) is float and v.is_integer() else v
    body = json.dumps([normalize(v) for v in data], allow_nan=False, separators=(",", ":")).encode()
    return dict(digest=hashlib.sha256(body).hexdigest(), count=len(rows), normalized_bytes=len(body))
