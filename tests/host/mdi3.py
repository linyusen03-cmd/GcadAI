"""S09. Only the dedicated Lab PID with fresh A/B/C fixtures and a controlled v2 endpoint."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]


def require(ok, message):
    if not ok:
        raise RuntimeError(message)


def exercise(args, stream):
    base = ROOT / "sandbox/m2" / args.run
    require(base.resolve(strict=True) == base, "Unexpected run directory")
    ready = json.loads((base / "lab/ready.json").read_text(encoding="utf-8"))
    start = json.loads((base / "start.json").read_text("utf8"))
    require(ready["pid"] == args.pid == start["pid"] and start["controlled"] and
            str(ready["startTicks"]) == start["start"], "Lab PID mismatch")
    executable, = (base / "clients").glob("*/gcadai.exe")
    sdk = executable.parent / "src/gcadai-python"
    require(sdk.resolve(strict=True) == sdk and sys.flags.no_site, "Unexpected client")
    sys.path.insert(0, str(sdk))
    from gcadai import Client, GcadError
    from gcadai.documents import comparing_document, select_document
    paths = {k: base / k / "同名测试.dwg" for k in "ABC"}
    a, b, c = paths.values()

    def hashes():
        result = {}
        for key, path in paths.items():
            require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Redirected DWG")
            actual = sha256(path.read_bytes()).hexdigest().upper()
            expected = ("7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54" if key == "A"
                        else path.with_suffix(".dwg.sha256").read_text(encoding="ascii"))
            require(actual == expected, f"Unregistered or changed {key}")
            result[key] = actual
        return result

    def log(stage, data):
        stream.write(json.dumps({"stage": stage, "time": time.time(), "data": data},
                                ensure_ascii=False, allow_nan=False) + "\n")
        stream.flush()

    class Recorded(Client):
        def send(self, request, **options):
            if request["action"] == "document":
                log("request", request)
            result = super().send(request, **options)
            if request["action"] == "document" or not result["ok"]:
                log("receipt", result)
            if request["action"] == "document" and result["ok"]:
                self.last_switch = result["data"]["switchId"]
            return result

    def lab(action, key=None):
        cmd = [sys.executable, "-I", "-S", "-B", "-X", "utf8",
               str(ROOT / "tests/GcadAI.Lab/lab.py"), args.run, action]
        if key:
            cmd.append(key)
        p = subprocess.run(cmd, timeout=25, capture_output=True, encoding="utf-8")
        require(p.stdout, f"Check Lab receipt: {p.stderr[-300:]}")
        reply = json.loads(p.stdout)
        log("lab." + action, reply)
        require(p.returncode == 0 and reply["ok"], f"Lab {action} {key}: {reply}")
        return reply["result"]

    def inspect(key, opened, *, read_only=False, rebind=False):
        state = (cad.rebind_current if rebind else cad.current)(paths[key])
        log("current." + key, state)
        native = lab("status")
        model = native["model"]
        active = state["active"]
        require(set(native["opened"]) == set(opened)
                and set(native["opened"].values()) == {str(paths[k]) for k in opened}
                == {d["path"] for d in state["documents"]}
                and model["path"] == native["active"] == str(paths[key])
                and model["readOnly"] == active["isReadOnly"] == read_only
                and model["count"] == (0 if key == "A" else 1)
                and model["dbmod"] == active["dbmod"] == active["cmdActive"] == 0
                and active["target"]["space"] == "model" and active["unit"] == "mm"
                and not state["blocked"] and state["pendingWriteId"] is None, "Unsafe document state")
        if key != "A":
            x = 2000 if key == "B" else 3000
            row = model["entities"][0]
            require(row["layer"] == "M2_" + key and row["feature"] ==
                    {"start": [x, 0, 0], "end": [x, 500, 0]}, "Incorrect Lab marker")
        return active, model

    def marker(key, model, data):
        log("marker." + key, data)
        row = data["entities"][0]
        other = model["entities"][0]
        require(len(data["entities"]) == data["modelCount"] == 1 and row["layer"] == other["layer"]
                and row["handle"] == other["handle"]
                and all(row[k] == other["feature"][k] for k in ("start", "end")), "Crossed handles")
        return row["handle"]

    def denied(code, operation):
        try:
            operation()
        except GcadError as exc:
            log("denied", exc.response)
            require(exc.response["code"] == code, str(exc))
            return
        raise RuntimeError("Expected " + code)

    initial = hashes()
    log("initial", initial)
    with Recorded.connect(pid=args.pid, session_id=args.session, timeout=40) as cad:
        cap = cad.call("capabilities")
        log("capabilities", cap)
        require(cap["controlledWrite"] and cap["clientDirectory"] == str(executable.parent) and "document" in cap["actions"] and not cap["inspectionOnly"]
                and not cap["sandboxOnly"] and not cap["autoSave"] and not cap["testPaths"], "Wrong endpoint")
        first, _ = inspect("A", "A")
        lab("open", "C")
        source, model = inspect("C", "AC", rebind=True)
        target = source["target"]
        handle = marker("C", model, cad.call("query", target=target))
        common = dict(document_id=target["documentId"], if_revision=source["revision"], space="Model")
        denied("WRONG_DOCUMENT", lambda: cad.call("document", target=target, method="activate_document",
               args=dict(common, if_dbmod=0, path=str(a), target_document_id=target["documentId"])))
        denied("STALE_READ", lambda: cad.call("document", target=target, method="open_read_only",
               args=dict(common, if_dbmod=1, path=str(b))))
        denied("ALREADY_OPEN", lambda: cad.call("document", target=target, method="open_read_only",
               args=dict(common, if_dbmod=0, path=str(a))))
        require(inspect("C", "AC")[0] == source, "Rejected request switched drawing")

        with comparing_document(cad, c, b, open_read_only=True, close_temporary=True) as old:
            selected, other = inspect("B", "ABC", read_only=True)
            require(selected["target"] == old.target and not selected["writeEnabled"], "Not read-only")
            require(marker("B", other, old.query([handle])) == handle, "Not a shared handle")
            result = old.read("query_entities")
            log("extended.B", result)
            require(result["result"]["entities"][0]["layer"] == "M2_B", "Wrong extended query")
        restored, model = inspect("C", "AC")
        require(restored["target"]["documentId"] == target["documentId"]
                and restored["target"]["activationId"] > old.target["activationId"], "Old C lease")
        marker("C", model, cad.call("query", target=restored["target"], handles=[handle]))
        with Recorded.connect(pid=args.pid, session_id=args.session) as other:
            denied("STALE_ACTIVATION", lambda: other.call("read", target=target, method="get_layers", args=common))

        def fail_read():
            with comparing_document(cad, c, b, open_read_only=True, close_temporary=True) as reopened:
                require(reopened.target["documentId"] != old.target["documentId"], "Reused B identity")
                reopened.query(["not-a-handle"])

        denied("BAD_HANDLES", fail_read)
        inspect("C", "AC")
        select_document(cad, c, a)
        inspect("A", "AC")
        with comparing_document(cad, a, c) as opened:
            require(opened.target["documentId"] == target["documentId"], "C was reopened")
            snapshot = cad.current(str(c))["active"]
            denied("CLOSE_DENIED", lambda: cad.call("document", target=opened.target, method="restore_document",
                   args=dict(common, if_revision=snapshot["revision"], if_dbmod=snapshot["dbmod"],
                             path=str(a), target_document_id=first["target"]["documentId"],
                             switch_id=cad.last_switch, close_temporary=True)))
            marker("C", inspect("C", "AC")[1], opened.query([handle]))
        inspect("A", "AC")

        # A Lab activation stands in for the user. The visit must not switch back to A or close B.
        lab("openreadonly", "B")
        user_b = inspect("B", "ABC", read_only=True, rebind=True)[0]["target"]
        select_document(cad, b, a)

        def external_switch():
            with comparing_document(cad, a, c):
                inspect("C", "ABC")
                lab("activate", "B")

        denied("UNVERIFIED_DOCUMENT", external_switch)
        active, _ = inspect("B", "ABC", read_only=True, rebind=True)
        require(active["target"]["documentId"] == user_b["documentId"], "Intervening selection lost")
        lab("close", "B")
        if cad.call("documents")["active"]["target"]["expectedPath"] == str(a):
            inspect("A", "AC", rebind=True)
            select_document(cad, a, c)
        require(inspect("C", "AC", rebind=True)[0]["target"]["documentId"] == target["documentId"],
                "Lab C identity changed")
        lab("close", "C")
        final, _ = inspect("A", "A", rebind=True)
        require(first["target"]["documentId"] == final["target"]["documentId"]
                and final["target"]["activationId"] > first["target"]["activationId"]
                and initial == hashes(), "Changed original or disk file")
        log("pass", {"run": args.run, "handle": handle, "initial": first, "final": final, "files": initial})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    args = parser.parse_args()
    require(re.fullmatch(r"(?:m3|p0c)[A-Za-z0-9_-]{0,61}", args.run), "Wrong run name")
    evidence = ROOT / "reports/runs" / f"mdi3-{args.run}-{uuid4().hex}.jsonl"
    print(evidence, flush=True)
    with evidence.open("x", encoding="utf-8") as stream:
        exercise(args, stream)
    print("PASS S09")


if __name__ == "__main__":
    main()
