"""Smoke test for the ordinary artifact. All drawing switches belong to the separate Lab driver."""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import Case, Client, Pipe, ROOT, make_request, require
from gcadai import GcadError
from gcadai.operations import Operations


class Release(Case):
    def __init__(self, run, pid, session, output):
        self.run, self.pid, self.session, self.out = run, pid, session, output
        self.base = ROOT / "sandbox/m2" / run
        ready = json.loads((self.base / "lab/ready.json").read_text(encoding="utf-8"))
        require(self.base.resolve(strict=True) == self.base and ready["pid"] == pid, "Not this fixture process")
        self.cad = Client.connect(pid=pid, session_id=session)
        cap = self.cad.call("capabilities")
        self.log("capabilities", cap)
        require(cap["inspectionOnly"] and not cap["sandboxOnly"] and not cap["testPaths"] and not cap["prompts"]
                and cap["maxCreate"] == cap["maxUpdate"] == 0
                and cap["maxBlockReferences"] == cap["maxBlockAttributes"] == 0 and set(cap["actions"]) ==
                {"discover", "capabilities", "status", "documents", "read", "subscribe", "changes"}
                and set(cap["methods"]) == {"get_layers", "get_selection", "query_entities", "verify_entities",
                                              "read_block", "catalog", "read_group", "inspect_shared_block"},
                "Unexpected release capability or permission")

    def bound(self, key):
        path = self.path(key)
        s = self.cad.rebind_current(path)
        self.log("active", s)
        a = s["active"]
        require(a["cmdActive"] == a["dbmod"] == 0 and not a["writeEnabled"] and a["unit"] == "mm"
                and s["inspectionOnly"] and not s["pendingWriteId"], "Wrong read-only state")
        check = self.lab("status")
        require(check["active"] == path == s["activeDatabasePath"] and
                set(check["opened"].values()) == {r["path"] for r in s["documents"]}, "Path or inventory")
        ops = Operations(self.cad, path)
        layers = ops.read("get_layers")["result"]
        rows = ops.read("query_entities", dict(fields=["handle", "type", "layer", "start", "end"],
                                              summary=True, limit=5))["result"]
        self.log("observed", dict(layer=layers, rows=rows))
        require(check["model"]["count"] == rows["count"] and layers["count"] == s["summary"]["layerCount"],
                "Independent layer or object comparison")
        if key in ("B", "C"):
            line, = rows["entities"]
            x = 2000 if key == "B" else 3000
            require(line["layer"] == "M2_" + key and line["start"] == [x, 0, 0] and line["end"] == [x, 500, 0]
                    and line["handle"] == check["model"]["entities"][0]["handle"], "Marker mismatch")
        print(key, a["target"]["documentId"][:8], a["target"]["activationId"], rows["count"], flush=True)
        return a, rows

    def policies(self):
        a, rows = self.bound("A")
        require(not rows["count"], "Need the blank A")
        target = a["target"]
        request = make_request("validate", target=target, coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                               operations=[dict(id="probe", op="line", start=[0, 0, 0], end=[1, 0, 0], layer="0")])
        try:
            self.cad.send(request)
        except GcadError as exc:
            require(exc.response["code"] == "INSPECTION_ONLY", "Unexpected SDK refusal")
            self.log("sdk-refusal", exc.response)
        else:
            raise RuntimeError("SDK admitted a write preflight")
        # A valid, non-mutating preflight must also be rejected by the running DLL itself.
        pipe = Pipe(self.cad.endpoint)
        try:
            reply = json.loads(pipe.exchange(json.dumps(request).encode(), 12))
        finally:
            pipe.close()
        self.log("host-refusal", reply)
        require(reply["requestId"] == request["requestId"] and not reply["ok"] and
                reply["code"] == "INSPECTION_ONLY" and not reply["saved"] and reply["committed"] is False,
                "Unexpected host refusal")
        require(self.bound("A") == (a, rows), "Changed blank A")
        return a

    def mcp(self, b, marker):
        base = {"pid": self.pid, "session_id": self.session}
        target = b["target"]
        bind = dict(base, document_id=target["documentId"], activation_id=target["activationId"],
                    expected_path=self.path("B"), if_revision=b["revision"], expected_insunits=b["insunits"])
        calls = [("initialize", {"protocolVersion": "2025-11-25", "capabilities": {},
                                 "clientInfo": {"name": "gcadai-release", "version": "1"}}),
                 ("notifications/initialized", {}), ("tools/list", {})]
        tests = [("ping", base), ("get_active_document", dict(base, expected_path=self.path("B"))),
                 ("get_layers", bind), ("get_selection", bind),
                 ("query_entities", dict(bind, fields=["handle", "type", "layer", "start", "end"])),
                 ("verify_entities", dict(bind, checks=[{"handle": marker["handle"], "expect": {"layer": "M2_B"}}])),
                 ("create_entities_batch", dict(bind, dry_run=True, entities=[{"type": "Line"}])),
                 ("update_entities_batch", dict(bind, dry_run=True, updates=[{"handle": marker["handle"]}]))]
        calls.extend(("tools/call", {"name": n, "arguments": a}) for n, a in tests)
        requests = [dict(jsonrpc="2.0", method=m, params=p, **({} if i == 1 else {"id": i}))
                    for i, (m, p) in enumerate(calls)]
        process = subprocess.run([sys.executable, "-I", "-B", "-S", "-X", "utf8",
                                  str(ROOT / "adapters/gcadai-mcp/server.py")],
                                 input="".join(json.dumps(row) + "\n" for row in requests), encoding="utf-8",
                                 capture_output=True, check=True, timeout=60)
        replies = [json.loads(line) for line in process.stdout.splitlines()]
        self.log("mcp", dict(requests=requests, replies=replies))
        require([v["id"] for v in replies] == [v["id"] for v in requests if "id" in v] and
                {t["name"] for t in replies[1]["result"]["tools"]} == {n for n, _ in tests}, "MCP handshake")
        data = [r["result"]["structuredContent"] for r in replies[2:]]
        require(all(not r["result"]["isError"] for r in replies[2:8]) and data[0]["adapter_read_only"] and
                data[1]["binding"] == bind and data[2]["result"]["count"] == 2 and
                data[3]["result"]["count"] == 0 and data[4]["result"]["entities"] == [marker] and
                data[5]["result"]["passed"] == 1 and all(d["code"] == "READ_ONLY" for d in data[6:]),
                "Adapter command or read-only policy")
        print("MCP 6 reads, 2 refused", flush=True)

    def run_checks(self):
        a = self.policies()
        # Hold a second, independently pinned task while this client follows new tasks.
        previous = Client.connect(pid=self.pid, session_id=self.session)
        old = Operations(previous, self.path("A"))
        sub = self.cad.call("subscribe", target=a["target"])
        self.log("subscription", sub)
        self.command("open", "B", "B")
        # No implicit task switch or page continuation.
        for expected in ("WRONG_DOCUMENT", "STALE_ACTIVATION"):
            try:
                old.read("query_entities")
            except GcadError as exc:
                self.log("rejected", exc.response)
                require(exc.response["code"] == expected, f"Read policy: {exc}")
            else:
                raise RuntimeError("Expired read binding survived")
            if expected == "WRONG_DOCUMENT":
                b, rows = self.bound("B")
                self.mcp(b, rows["entities"][0])
                require(self.bound("B") == (b, rows), "Adapter changed B")
                self.command("activate", "A", "A")
                self.bound("A")
        previous.close()
        self.command("close", "A", "B")
        self.bound("B")
        self.command("open", "A", "A")
        current, _ = self.bound("A")
        require(current["target"]["documentId"] != a["target"]["documentId"], "Reopened document ID")
        self.command("close", "A", "B")
        self.command("close", "B", None)
        self.cad.reconnect()
        empty = self.cad.call("status")
        self.log("no-document", empty)
        require(not empty["documents"] and not empty["active"] and self.lab("status")["active"] is None,
                "Last close did not leave an empty session")
        self.command("open", "C", "C")
        self.bound("C")
        self.command("open", "E", "E")
        a, rows = self.bound("E")
        require(rows["count"] == 1002, "E count")
        ops = Operations(self.cad, self.path("E"))
        page = ops.read("query_entities", {"block_names": ["M24_TAGGED"], "attribute_equals": {"ID": "ID-0500"},
                                          "fields": ["handle", "name", "position", "attributes"]})
        self.log("filtered", page)
        block, = page["result"]["entities"]
        require(block["position"] == [1900, 360, 0], "Attribute and position mismatch")
        sub = self.cad.call("subscribe", target=a["target"])
        delta = self.cad.call("changes", target=a["target"], since=sub["sequence"])
        self.log("changes", delta)
        require(not delta["changes"] and not delta["requiresReread"], "Unexpected E delta")
        require(self.cad.current(self.path("E"))["active"]["dbmod"] == 0, "Dirty E")
        self.log("pass", "release")
        print("PASS release", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    args = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Run name")
    require(sys.flags.isolated and sys.flags.no_site and importlib.util.find_spec("win32com") is None
            and importlib.util.find_spec("pythoncom") is None, "Use isolated -I -S client with no COM modules")
    report = ROOT / "reports/runs" / f"release-{args.run}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf8") as output:
        case = Release(args.run, args.pid, args.session, output)
        with case.cad:
            case.run_checks()
