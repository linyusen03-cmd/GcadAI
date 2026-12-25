"""Read-only M1 host smoke test after the user's manual NETLOAD."""

import argparse
from datetime import datetime, timezone
import json
from pathlib import Path
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "src" / "gcadai-python"))
from gcadai import Client, GcadError, TransportError, make_request


def probe(client, dwg):
    calls = []

    def read(name, **fields):
        result = client.send(make_request(name, **fields))
        calls.append(result)
        if not result["ok"]:
            raise GcadError(result)
        return result["data"]

    cap = read("capabilities")
    if not cap["sandboxOnly"] or cap["blocked"] or cap.get("pendingWriteId"):
        raise ValueError("会话有未核清的写入或不属于测试版本。")
    before = read("status")
    active = before.get("active")
    if not active or active["documentCount"] != 1 or not active["isActive"]:
        raise ValueError("请核对当前仅打开专用测试图。")
    target = active["target"]
    if target["expectedPath"].casefold() != str(dwg).casefold() or target["space"] != "model":
        raise ValueError("测试图完整路径或空间不符。")
    query = read("query", target=target)
    after = read("status")
    if active != after.get("active"):
        raise ValueError("两次状态读取结果有变化，请检查命令状态和图纸。")
    return {
        "checkedUtc": datetime.now(timezone.utc).isoformat(),
        "processId": client.endpoint.pid,
        "sessionId": client.endpoint.session_id,
        "target": target,
        "modelCount": query["modelCount"],
        "unit": active["unit"],
        "readOnly": active["isReadOnly"],
        "cmdActive": active["cmdActive"],
        "calls": calls,
    }


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description="GcadAI 只读接入检查")
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    args = parser.parse_args()
    try:
        with Client.connect(pid=args.pid, session_id=args.session) as client:
            result = probe(client, ROOT / "sandbox" / "rack-demo.dwg")
        folder = ROOT / "reports" / "runs"
        folder.mkdir(parents=True, exist_ok=True)
        file = folder / f"probe-{uuid4().hex}.json"
        with file.open("x", encoding="utf-8") as out:
            json.dump(result, out, ensure_ascii=False, indent=2)
        result.pop("calls")
        result["evidence"] = str(file)
        print(json.dumps(result, ensure_ascii=False, indent=2))
        return 0
    except (GcadError, TransportError, OSError, KeyError, ValueError) as exc:
        print(json.dumps({"ok": False, "message": str(exc)}, ensure_ascii=False))
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
