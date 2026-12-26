"""GcadAI v2 命令行。完整 JSON 仅按原文发送，不替写请求选择目标。"""

import argparse
import json
import sys
from pathlib import Path

from .client import Client, GcadError, discover, make_request
from .operations import READ_METHODS
from .presentation import MODES, expand_rows, present
from .transport import TransportError


PROMPTS = ("point", "twoPoints", "two_points", "angle", "distance", "integer", "real", "string",
           "keyword", "entity", "selection")
TARGET_FIELDS = ("sessionId", "documentId", "expectedPath", "activationId", "space")


def _unique(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"重复的 JSON 字段 {key}")
        result[key] = value
    return result


def _object(text=None, file=None):
    if file is not None:
        text = file.read_text(encoding="utf-8-sig")
    if text is None:
        return {}
    value = json.loads(text, object_pairs_hook=_unique)
    if not isinstance(value, dict):
        raise ValueError("要求 JSON 对象。")
    return value


def current_result(client, path=None):
    data = client.current(path)
    return {"ok": True, "verified": True, "version": 2, "channel": "dotnet",
            "processId": client.endpoint.pid, "sessionId": client.endpoint.session_id, "data": data}


def _parser():
    p = argparse.ArgumentParser(prog="gcadai", description="浩辰 CAD 2026 本机协议 v2 客户端")
    p.add_argument("--pid", type=int, help="目标进程 PID")
    p.add_argument("--session", help="目标插件会话标识")
    p.add_argument("--timeout", type=float, default=12, help="单次超时秒数")
    subs = p.add_subparsers(dest="action", required=True)
    for name in ("discover", "capabilities", "status", "documents"):
        subs.add_parser(name)
    current = subs.add_parser("current", help="只读核实当前图及图层")
    current.add_argument("--path", help="预期的完整 DWG 路径")
    subs.add_parser("send").add_argument("file", type=Path)
    for name in ("request_status", "cancel"):
        subs.add_parser(name).add_argument("reference_id")
    read = subs.add_parser("read", help="按当前图的变化序号读取")
    read.add_argument("method", choices=READ_METHODS)
    source = read.add_mutually_exclusive_group(required=True)
    source.add_argument("--path", help="新读取任务的完整 DWG 路径")
    source.add_argument("--binding", type=Path, help="前一页 read 的完整响应文件")
    params = read.add_mutually_exclusive_group()
    params.add_argument("--args", help="业务参数 JSON 对象，绑定字段由客户端生成")
    params.add_argument("--args-file", type=Path, help="业务参数 JSON 文件")
    read.add_argument("--output", choices=MODES, default="full")
    changes = subs.add_parser("changes", help="使用原订阅的目标和游标查询增量")
    changes.add_argument("--binding", type=Path, required=True, help="subscribe 或 changes 的完整响应文件")
    changes.add_argument("--since", type=int, help="原订阅序号，默认使用文件中的 sequence")
    for name in ("query", "verify", "prompt", "undo", "subscribe"):
        action = subs.add_parser(name)
        action.add_argument("--path", required=True)
        if name == "prompt":
            action.add_argument("--kind", choices=PROMPTS, default="point")
            options = action.add_mutually_exclusive_group()
            options.add_argument("--options", help="原生输入选项 JSON 对象")
            options.add_argument("--options-file", type=Path)
        elif name == "undo":
            action.add_argument("--source", required=True, help="最近一次写入的 requestId")
        elif name in ("query", "verify"):
            action.add_argument("--handles", nargs="+", required=name == "verify")
            action.add_argument("--output", choices=MODES, default="full")
    return p


def _binding(args):
    if not getattr(args, "binding", None):
        return None
    old = _object(file=args.binding)
    accepted = ("read",) if args.action == "read" else ("subscribe", "changes")
    if (old.get("version") != 2 or old.get("channel") != "dotnet" or old.get("ok") is not True
            or old.get("action") not in accepted or not isinstance(old.get("data"), dict)
            or type(old.get("processId")) is not int or not isinstance(old.get("sessionId"), str)
            or type(old.get("activationId")) is not int or not all(old.get(k) for k in TARGET_FIELDS)):
        raise ValueError("请提供原任务成功的完整 v2 响应。")
    if args.pid not in (None, old["processId"]) or args.session not in (None, old["sessionId"]):
        raise ValueError("原任务与指定进程或会话不符。")
    args.pid, args.session = old["processId"], old["sessionId"]
    if args.action == "changes":
        data = old["data"]
        if (data.get("documentId") != old["documentId"]
                or old["action"] == "changes" and data.get("requiresReread") is not False
                or old["action"] == "subscribe" and data.get("activationId") != old["activationId"]):
            raise ValueError("增量存在缺口或文档不符，请重新订阅并全量读取。")
        if args.since is None:
            args.since = data.get("sequence")
        if type(args.since) is not int or not 0 <= args.since <= 9007199254740991:
            raise ValueError("无效变化游标。")
    return old


def _execute(client, args, old):
    action = args.action
    if action == "current":
        return current_result(client, args.path)
    if action == "send":
        return client.send(_object(file=args.file))
    extra = {}
    if action in ("cancel", "request_status"):
        extra.update(sessionId=args.session, referenceId=args.reference_id)
    if action in ("query", "verify", "prompt", "undo", "subscribe", "changes", "read"):
        active = client.bind(old["expectedPath"] if old else args.path)
        target = active["target"]
        if old and any(old[k] != target[k] for k in TARGET_FIELDS):
            raise ValueError("原任务的文档、激活序号或空间已改变。")
        extra["target"] = target
        if getattr(args, "handles", None):
            extra["handles"] = args.handles
        if action == "read":
            params = _object(args.args, args.args_file)
            if {"document_id", "if_revision", "expected_insunits", "space"}.intersection(params):
                raise ValueError("读取参数不能覆盖文档绑定、空间或版本。")
            if params.get("offset", 0) and not old:
                raise ValueError("继续分页须用 --binding 引用上次读取的完整响应。")
            revision = active.get("revision")
            if type(revision) is not int or (old and old["data"].get("revision") != revision):
                raise ValueError("原读取的变化序号不符，请重新开始分页。")
            space = "Model" if target["space"] == "model" else active.get("layout")
            if not isinstance(space, str) or not space:
                raise ValueError("未取得当前空间名称。")
            if old and target["space"] == "layout" and old["data"]["result"].get("space") != space:
                raise ValueError("原读取的布局名称与当前布局不一致。")
            extra.update(method=args.method, args={**expand_rows(args.method, params),
                         "document_id": target["documentId"], "space": space, "if_revision": revision})
        elif action == "changes":
            extra["since"] = args.since
        elif action == "prompt":
            extra["kind"] = args.kind
            if args.options is not None or args.options_file is not None:
                extra["options"] = _object(args.options, args.options_file)
        elif action == "undo":
            extra["referenceId"] = args.source
    output = client.send(make_request(action, **extra))
    if output["ok"] and action in ("read", "query", "verify"):
        data = output["data"]
        if action == "read" and data.get("revision") != revision:
            raise ValueError("响应变化序号不符，请重新读取。")
        view = present(data["result"] if action == "read" else data, args.output)
        if args.output == "summary" and "clientSummary" in view:
            view["clientSummary"]["details"] = "按同一版本和筛选条件以 --output full 重新读取。"
        output["data"] = {**data, "result": view} if action == "read" else view
    return output


def run(args):
    if args.action == "discover":
        found = discover(args.timeout, pid=args.pid, session_id=args.session)
        output = {"ok": any(r["ok"] for r in found), "instances": found,
                  "failed": sum(not r["ok"] for r in found)}
        if not found:
            output.update(code="NO_ENDPOINT", message="未发现匹配的 v2 端点，请核对插件版本和加载状态。")
        return output
    if args.action in ("cancel", "request_status") and not args.session:
        raise ValueError("请用 --session 指定原请求的会话标识。")
    old = _binding(args)
    with Client.connect(pid=args.pid, session_id=args.session, timeout=args.timeout) as client:
        return _execute(client, args, old)


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    args = _parser().parse_args()
    try:
        output = run(args)
    except GcadError as exc:
        output = exc.response
    except TransportError as exc:
        output = {"ok": False, "code": "TRANSPORT", "message": str(exc), "requestId": exc.request_id,
                  "sessionId": exc.session_id, "committed": None}
    except (OSError, ValueError, KeyError, RecursionError) as exc:
        output = {"ok": False, "code": "CLIENT_ERROR", "message": str(exc)}
    print(json.dumps(output, ensure_ascii=False, allow_nan=False, indent=2))
    return 0 if output["ok"] else 2
