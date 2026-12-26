"""Opt-in native editor tests on the isolated A fixture. No automatic keyboard input or edits."""
import argparse
import json
from pathlib import Path
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from mdi import Case, require
from gcadai import make_request


STEPS = [
    ("point", "单点", [125, 300, 0], {}),
    ("two_points", "左柱脚", [[100, 100, 0], [5100, 100, 0]], {"second_message": "M2输入·右柱脚"}),
    ("real", "柱高", 3000, {"min": 1, "max": 10000}),
    ("integer", "数量", 3, {"min": 1, "max": 16}),
    ("distance", "距离", 2500, {"min": 1}),
    ("angle", "角度", 30, {}),
    ("string", "中文名称", "光伏支架", {}),
    ("keyword", "关键字", "Left", {"keywords": ["Left", "Right"]}),
]
if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", required=True, type=int)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=["defaults", "timeout", "cancel"] + [r[0] for r in STEPS])
    args = ap.parse_args()
    require(args.run.isascii() and args.run.replace("-", "").replace("_", "").isalnum(), "Run name")
    file = ROOT / "reports" / "runs" / f"prompt-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf-8") as out:
        case = Case(args.run, args.pid, args.session, out)
        with case.cad:
            t, initial = case.expect("A", empty=True)
            before = case.cad.current(case.path("A"))["active"]
            for kind, label, expected, opts in STEPS:
                if args.case != "defaults" and args.case != kind and not (
                        args.case == "timeout" and kind == "integer" or args.case == "cancel" and kind == "two_points"):
                    continue
                options = {**opts, "message": "M2输入·" + label, "default": expected,
                           "timeout_ms": 500 if args.case == "timeout" else 150000}
                req = make_request("prompt", target=t, kind=kind, options=options)
                case.log("prompt", req)
                start = time.monotonic()
                result = case.cad.send(req, timeout=180)
                case.log("result", {"reply": result, "elapsed": time.monotonic() - start})
                print(kind, result["code"], result["data"], flush=True)
                require(result["committed"] is False and not result["saved"], "Unexpected side effect")
                if args.case in ("timeout", "cancel"):
                    require(result["code"] == ("TIMEOUT" if args.case == "timeout" else "CANCELLED"), "Wrong status")
                else:
                    require(result["ok"] and result["data"]["value"] == expected
                            and result["data"]["used_default"], "Unexpected input")
                after = case.cad.current(case.path("A"))["active"]
                require(after["target"] == t and after["dbmod"] == before["dbmod"]
                        and after["cmdActive"] == 0, "Prompt changed drawing state")
            require(case.expect("A")[1] == initial, "Unexpected entities")
            case.log("pass", args.case)
    print("PASS", args.case)
