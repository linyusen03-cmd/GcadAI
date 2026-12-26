"""M2.1 只读探针。只打印 JSON，不写文件、不确认回执、不读取图元。"""

import argparse
import json
from pathlib import Path
import sys

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "src" / "gcadai-python"))
from gcadai import Client, GcadError, TransportError
from gcadai.cli import current_result


def probe(client, dwg=None):
    before = client.current(dwg)
    result = current_result(client, dwg)
    after = result["data"]
    if before["active"] != after["active"] or before["summary"] != after["summary"]:
        raise ValueError("两次核实期间图纸状态或图层发生变化，请重新接入。")
    return result


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    parser = argparse.ArgumentParser(description="GcadAI v2 只读接入检查")
    parser.add_argument("--pid", type=int)
    parser.add_argument("--session")
    parser.add_argument("--path", help="预期的完整 DWG 路径")
    parser.add_argument("--timeout", type=float, default=12)
    args = parser.parse_args()
    try:
        with Client.connect(pid=args.pid, session_id=args.session, timeout=args.timeout) as client:
            result = probe(client, args.path)
    except GcadError as exc:
        result = exc.response
    except (TransportError, OSError, ValueError) as exc:
        result = {"ok": False, "verified": False, "message": str(exc)}
    print(json.dumps(result, ensure_ascii=False, allow_nan=False, indent=2))
    return 0 if result["ok"] else 2


if __name__ == "__main__":
    raise SystemExit(main())
