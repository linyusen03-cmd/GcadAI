"""GcadAI command-line entry point."""

import argparse
import json
import sys
from pathlib import Path

from .client import Client, GcadError, discover, make_request
from .transport import TransportError


def _unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"重复的 JSON 字段 {key}")
        result[key] = value
    return result


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    p = argparse.ArgumentParser(prog="gcadai", description="浩辰 CAD 2026 本机测试客户端")
    p.add_argument("--pid", type=int, help="目标测试进程 PID")
    p.add_argument("--session", help="目标插件会话标识")
    p.add_argument("--timeout", type=float, default=12, help="单次超时秒数")
    subs = p.add_subparsers(dest="action", required=True)
    for name in ("discover", "capabilities", "status", "documents"):
        subs.add_parser(name)
    subs.add_parser("send").add_argument("file", type=Path)
    for name in ("request_status", "cancel"):
        subs.add_parser(name).add_argument("reference_id")
    for name in ("query", "verify", "prompt", "undo"):
        action = subs.add_parser(name)
        action.add_argument("--path", required=True)
        if name == "prompt":
            action.add_argument("--kind", choices=("point", "twoPoints"), default="point")
        elif name == "undo":
            action.add_argument("--source", required=True, help="最近一次写入的 requestId")
        else:
            action.add_argument("--handles", nargs="+", required=name == "verify")
    args = p.parse_args()
    try:
        if args.action == "discover":
            found = discover(args.timeout)
            output = {"ok": bool(found) and all(r["ok"] for r in found), "instances": found}
        else:
            with Client.connect(pid=args.pid, session_id=args.session, timeout=args.timeout) as client:
                extra = {}
                if args.action == "send":
                    req = json.loads(args.file.read_text(encoding="utf-8-sig"), object_pairs_hook=_unique)
                else:
                    if args.action in ("cancel", "request_status"):
                        if not args.session:
                            raise ValueError("请用 --session 指定原请求的会话标识。")
                        extra.update(sessionId=args.session, referenceId=args.reference_id)
                    if args.action in ("query", "verify", "prompt", "undo"):
                        extra["target"] = client.bind(args.path)["target"]
                        if getattr(args, "handles", None):
                            extra["handles"] = args.handles
                        if args.action == "prompt":
                            extra["kind"] = args.kind
                        if args.action == "undo":
                            extra["referenceId"] = args.source
                    req = make_request(args.action, **extra)
                output = client.send(req)
    except GcadError as exc:
        output = exc.response
    except TransportError as exc:
        output = {"ok": False, "code": "TRANSPORT", "message": str(exc), "requestId": exc.request_id,
                  "sessionId": exc.session_id, "committed": None}
    except (OSError, ValueError) as exc:
        output = {"ok": False, "code": "CLIENT_ERROR", "message": str(exc)}
    print(json.dumps(output, ensure_ascii=False, allow_nan=False, indent=2))
    return 0 if output["ok"] else 2
