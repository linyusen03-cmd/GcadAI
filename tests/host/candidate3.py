"""Run one named M3 acceptance slice with the DLL's extracted SDK and no COM packages."""

import argparse
from hashlib import sha256
import importlib.util
import json
from pathlib import Path
import re
import runpy
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
HOST = ("annotations3", "blocks3", "boundaries3", "dimension_more", "engineering3", "extra_p0",
        "mdi3", "pdf3", "regression3", "tables3", "vector_export", "viewports3", "embedded_sample")
BLOCKED = {"win32com", "pythoncom", "comtypes", "win32comext", "pywintypes"}


def require(condition, message):
    if not condition:
        raise RuntimeError(message)


def digest(file):
    require(file.resolve(strict=True) == file and file.is_file() and file.stat().st_nlink == 1, "Unexpected input")
    return sha256(file.read_bytes()).hexdigest().upper()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--sha", required=True)
    parser.add_argument("driver", choices=HOST)
    parser.add_argument("options", nargs=argparse.REMAINDER)
    args = parser.parse_args()
    require(sys.flags.no_site and sys.flags.isolated and sys.dont_write_bytecode and not sys.flags.optimize,
            "Require isolated Python -I -S -B without optimization")
    require(re.fullmatch("m3[A-Za-z0-9_-]{1,46}", args.run) and re.fullmatch("[a-f0-9]{32}", args.session)
            and all(importlib.util.find_spec(k) is None for k in BLOCKED), "Unexpected interpreter or identity")
    require(not any(x.split("=")[0] in ("--run", "--pid", "--session", "--sha") for x in args.options),
            "Conflicting identity options")
    base = ROOT / "sandbox/m2" / args.run
    lab = base / "lab"
    start = json.loads((base / "start.json").read_text("utf8"))
    ready = json.loads((lab / "ready.json").read_text("utf8"))
    binary = lab / "GcadAI.Plugin.dll"
    require(start["run"] == args.run and start["controlled"] and start["pid"] == args.pid == ready["pid"]
            and start["start"] == str(ready["startTicks"]) and Path(start["plugin"]) == binary
            and digest(binary) == start["sha"] == args.sha.upper(), "Wrong process, product or hash")
    exe, = (base / "clients").glob("*/gcadai.exe")
    sdk = exe.parent / "src/gcadai-python"
    require(sdk.resolve(strict=True) == sdk, "SDK location changed")
    files = {p.relative_to(sdk).as_posix(): digest(p) for p in sorted(sdk.glob("*/*.py"))}
    require(len(files) >= 8, "Missing embedded modules")
    first, = (exe.parent / "logs").glob(f"{args.pid}-*.jsonl")
    with first.open(encoding="utf-8-sig") as log:
        init = json.loads(log.readline())["detail"]
    require(init["version"] == start["version"] and init["sessionId"] == args.session and
            Path(init["clientDirectory"]) == exe.parent and init["processId"] == args.pid, "Session mismatch")
    output = ROOT / "reports/runs" / f"channel-{args.run}-{args.driver}-{uuid4().hex}.json"
    source = ROOT / "tests/host" / (args.driver + ".py")
    sid = dict(run=args.run, version=init["version"], binary=args.sha, pid=args.pid, session=args.session,
               client=digest(exe), mvid=exe.parent.name, driver=source.name, driver_digest=digest(source),
               args=args.options, sdk=files, started=time.time(), python=sys.version, no_site=True)
    attempted = []

    def refuse(event, data):
        if event == "import" and str(data[0]).split(".")[0].lower() in BLOCKED:
            attempted.append(str(data[0]))
            raise RuntimeError("This acceptance process has no fallback")

    sys.addaudithook(refuse)
    sys.path.insert(0, str(sdk))
    import gcadai
    import gcad_engineering
    require(all(Path(pkg.__file__).resolve().is_relative_to(sdk) for pkg in (gcadai, gcad_engineering)),
            "The embedded client is mandatory")
    opts = [] if args.driver == "embedded_sample" else [
        "--run", args.run, "--pid", str(args.pid), "--session", args.session]
    sys.argv = [str(source), *opts, *args.options]
    sid["ok"] = False
    try:
        try:
            runpy.run_path(str(source), run_name="__main__")
        except SystemExit as exc:
            if exc.code not in (0, None):
                raise
        loaded = sorted(m for m in sys.modules if m.split(".")[0] in {"gcadai", "gcad_engineering"})
        require(not attempted and BLOCKED.isdisjoint(sys.modules)
                and all(Path(sys.modules[m].__file__).resolve().is_relative_to(sdk) for m in loaded), "Mixed channels")
        sid.update(ok=True, modules=loaded)
    finally:
        sid.update(ended=time.time(), rejected_imports=attempted)
        with output.open("x", encoding="utf8") as result:
            json.dump(sid, result, ensure_ascii=False, indent=2)


if __name__ == "__main__":
    main()
