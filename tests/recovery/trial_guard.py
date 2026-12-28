"""Windows process and fixture identity. No automation library or endpoint client."""
import argparse
import ctypes as ct
from ctypes import wintypes as wt
from hashlib import sha256
import json
import os
from pathlib import Path
import re
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
HOST = Path(r"C:\浩辰CAD\浩辰CAD 2026\gcad.exe")
EMPTY = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"


def require(ok, reason):
    if not ok:
        raise RuntimeError(reason)


def parser():
    p = argparse.ArgumentParser()
    p.add_argument("--run", required=True)
    p.add_argument("--case", choices=("offline", "missing", "lost"), required=True)
    p.add_argument("--pid", type=int, required=True)
    p.add_argument("--start", type=int, required=True, help="UTC StartTime.Ticks, not a Unix timestamp")
    p.add_argument("--alias", choices=("A", "B"), default="A")
    return p


def validate_process(pid, start):
    require(os.name == "nt" and 0 < pid < 2**32, "Windows trial PID required")
    kernel, security = ct.WinDLL("kernel32", use_last_error=True), ct.WinDLL("advapi32", use_last_error=True)
    ptr, out = ct.c_void_p, ct.byref
    kernel.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
    kernel.OpenProcess.restype = wt.HANDLE
    kernel.CloseHandle.argtypes = [wt.HANDLE]
    kernel.ProcessIdToSessionId.argtypes = [wt.DWORD, ptr]
    kernel.GetProcessTimes.argtypes = [wt.HANDLE, ptr, ptr, ptr, ptr]
    kernel.QueryFullProcessImageNameW.argtypes = [wt.HANDLE, wt.DWORD, wt.LPWSTR, ptr]
    security.OpenProcessToken.argtypes = [wt.HANDLE, wt.DWORD, ptr]
    security.GetTokenInformation.argtypes = [wt.HANDLE, ct.c_int, ptr, wt.DWORD, ptr]
    security.EqualSid.argtypes = [ptr, ptr]

    def user(process):
        token = wt.HANDLE()
        require(security.OpenProcessToken(process, 8, out(token)), "Cannot confirm Windows user")
        try:
            raw, size = ct.create_string_buffer(1024), wt.DWORD()
            require(security.GetTokenInformation(token, 1, raw, len(raw), out(size)), "Missing token owner")
            return raw
        finally:
            kernel.CloseHandle(token)

    def session(proc):
        number = wt.DWORD()
        require(kernel.ProcessIdToSessionId(proc, out(number)), "Missing session")
        return number.value

    proc = kernel.OpenProcess(0x1000, False, pid)
    require(proc, "No authorized process")
    try:
        require(session(pid) == session(os.getpid()), "Wrong Windows session")
        created, end, system, elapsed = (ct.c_ulonglong() for _ in range(4))
        require(kernel.GetProcessTimes(proc, out(created), out(end), out(system), out(elapsed))
                and created.value + 504911232000000000 == start and not end.value, "PID reused or process exited")
        size = wt.DWORD(1024)
        image = ct.create_unicode_buffer(size.value)
        require(kernel.QueryFullProcessImageNameW(proc, 0, image, out(size)) and Path(image.value) == HOST,
                "Unexpected executable")
        mine, other = user(wt.HANDLE(-1)), user(proc)
        require(security.EqualSid(ptr.from_buffer(mine), ptr.from_buffer(other)), "Wrong Windows user")
    finally:
        kernel.CloseHandle(proc)


class Trial:
    def __init__(self, options):
        self.args = options
        require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", options.run), "Dedicated M3 run required")
        require(options.case != "lost" or options.alias == "A", "Lost-response trial is A only")
        self.base = ROOT / "sandbox/m2" / options.run
        self.path = self.base / options.alias / "同名测试.dwg"
        self.other = self.base / "A/同名测试.dwg"
        self.logdir = ROOT / "reports/runs"
        self.prefix = f"i3-{options.run}-{options.case}-{options.alias}"
        self.identity = dict(run=options.run, case=options.case, alias=options.alias, path=str(self.path),
                             pid=options.pid, start=str(options.start), userChecked=True, sessionChecked=True)
        require(self.logdir.resolve(strict=True) == self.logdir, "Redirected evidence directory")
        self.verify()

    def verify(self):
        validate_process(self.args.pid, self.args.start)
        for path in {self.other, self.path}:
            require(path.resolve(strict=True) == path and path.stat().st_nlink == 1
                    and 6 < path.stat().st_size < 4194304, "Unexpected fixture")
            expected = EMPTY if path == self.other else path.with_suffix(".dwg.sha256").read_text("ascii")
            require(sha256(path.read_bytes()).hexdigest().upper() == expected, "Modified fixture file")

    def require_registration(self):
        ready = json.loads((self.base / "lab/ready.json").read_text(encoding="utf8"))
        require(ready["pid"] == self.args.pid and ready["startTicks"] == self.args.start, "Wrong Lab registration")

    def journal(self, phase):
        log = self.logdir / f"{self.prefix}-{phase}-{uuid4().hex}.jsonl"
        print(log, flush=True)
        return log.open("x", encoding="utf8")

    def marker(self, phase):
        return self.logdir / f"{self.prefix}-{phase}.json"

    def save(self, phase, **data):
        payload = dict(self.identity, **data)
        with self.marker(phase).open("x", encoding="utf8") as f:
            json.dump(payload, f, ensure_ascii=False, allow_nan=False)
            f.flush()
            os.fsync(f.fileno())

    def load(self, phase, *, new_offline_process=False):
        path = self.marker(phase)
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Redirected record")
        data = json.loads(path.read_text(encoding="utf8"))
        skip = ("pid", "start") if self.args.case == "offline" and new_offline_process else ()
        require(all(data[k] == v for k, v in self.identity.items() if k not in skip), "Wrong run or identity")
        return data


def log(stream, stage, data):
    print(json.dumps(dict(stage=stage, time=time.time(), data=data), ensure_ascii=False, allow_nan=False),
          file=stream, flush=True)
