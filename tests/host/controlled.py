"""Controlled shipping binary, no product fixture authorization. Driver is only used for switching and audit."""
import argparse
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import ROOT, Client, Pipe, make_request, require
from guards import Guards
from block_cases import Lab, run_blocks
from standards import layout
from gcadai.operations import Operations


class ControlledBlocks(Lab):
    def __init__(self, case):
        self.run, self.alias, self.cad, self.log = case.run, "E", case.cad, case.log
        self.path = case.path("E")
        self.allowed = {case.path(key) for key in ("ABCDEFG" if (case.base / "lab/export.local").is_file() else "ABCDEF")}
        self.target = self.state()["active"]["target"].copy()
        self.ops = Operations(self.cad, self.path)


class Controlled(Guards):
    def __init__(self, args, out):
        self.run, self.pid, self.session, self.out = args.run, args.pid, args.session, out
        self.base = ROOT / "sandbox" / "m2" / self.run
        require(self.base.resolve(strict=True) == self.base and
                json.loads((self.base / "lab/ready.json").read_text())["pid"] == self.pid, "Unrecognized run")
        self.cad = Client.connect(pid=self.pid, session_id=self.session, timeout=65)
        cap = self.cad.call("capabilities")
        self.log("capabilities", cap)
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["sandboxOnly"] and
                not cap["testPaths"] and not cap["autoSave"] and not cap["copyDestination"]
                and "export_copy" not in cap["actions"] and "erase_markers" not in cap["methods"]
                and "update_shared_definition" not in cap["methods"] and "isolate_block" in cap["methods"]
                and cap["maxBlockReferences"] == 1000 and cap["maxBlockAttributes"] == 2000,
                "Wrong release or permissions")
        require(all(r["path"] in [self.path(k) for k in "ABCDEF"] for r in self.cad.call("documents")["documents"]),
                "Unexpected document in test instance")
        self.lab("status")

    def reject(self, request, codes):
        # Use an independent connection to check the host even if the SDK also blocks this operation.
        pipe = Pipe(self.cad.endpoint)
        try:
            result = json.loads(pipe.exchange(json.dumps(request).encode(), 15))
        finally:
            pipe.close()
        self.log("negative", result)
        require(result["requestId"] == request["requestId"] and not result["ok"] and
                result["code"] in codes and result["committed"] is False and not result["saved"], str(result))
        print("blocked", request.get("method") or request["action"], result["code"], flush=True)

    def protected(self):
        t, _ = self.expect("A", empty=True)
        state = self.cad.current(self.path("A"))["active"]
        require(state["writeEnabled"], "Write missing")
        fields = dict(document_id=t["documentId"], space="Model", if_revision=state["revision"], expected_insunits=4)
        for name in ("erase_markers",):
            self.reject(make_request("validate", target=t, method=name, args=fields,
                                     coordinates=dict(frame="WCS", unit="mm", angleUnit="deg")), {"SCOPE_DENIED"})
        # The denied file operation has no destination and cannot be used for an actual export.
        self.reject(make_request("export_copy", target=t, method="frame_copy", args=fields), {"SCOPE_DENIED"})
        self.reject(make_request("validate", target=t, method="create_entities_batch",
                                 args=dict(fields, entities=[dict(type="UnsupportedCustomShape", layer="0")]),
                                 coordinates=dict(frame="WCS", unit="mm", angleUnit="deg")), {"UNSUPPORTED_ENTITY"})
        require(self.cad.current(self.path("A"))["active"] == state, "Rejected requests modified A")
        self.expect("A", empty=True)

    def ordinary_edit(self):
        path = self.path("B")
        self.target, _ = self.expect("B")
        s = self.cad.current(path)["active"]
        require(s["writeEnabled"] and s["dbmod"] == 0, "B needs original clean marker")
        ops = Operations(self.cad, path)
        original = ops.read("query_entities")["result"]["entities"]
        line, = original
        plan = ops.validate("update_entities_batch", {"updates": [
            dict(handle=line["handle"], etag=line["etag"], set={"end": [2000, 875, 0], "color_index": 2})]})
        self.log("plan", plan)
        require(plan["preview"]["affected_count"] == 1 and
                ops.read("query_entities")["result"]["entities"] == original, "Unexpected preflight")
        ref = uuid4().hex
        self.log("pending", {"ref": ref, "original": original})

        def verify(reply):
            self.log("applied", reply)
            actual, = Operations(self.cad, path).read("query_entities")["result"]["entities"]
            self.log("edited", actual)
            require(actual["handle"] == line["handle"] and actual["end"] == [2000, 875, 0] and
                    actual["color_index"] == 2 and actual["layer"] == "M2_B" and actual["length"] == 875
                    and not reply["saved"] and reply["data"]["verified"], "B edit mismatch")
            native = self.lab("status")["model"]
            require(native["dbmod"] & 1 and native["entities"][0]["feature"]["end"] == actual["end"], "B native read")
        require(ops.apply(plan["validationId"], request_id=ref, verify=verify)["ok"], "Review B receipt")
        require(self.cad.current(path)["undoableRequestId"] == ref, "Wrong source")
        undo = self.cad.send(make_request("undo", target=self.target, referenceId=ref))
        self.log("undo", undo)
        require(undo["ok"] and undo["data"]["verified"] and not undo["saved"] and
                Operations(self.cad, path).read("query_entities")["result"]["entities"] == original, "B restore")
        self.expect("B")


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=("protected", "readonly", "across", "return_to_a", "reopen",
                                     "write_undo", "ordinary_edit", "shapes", "layers", "blocks", "attributes",
                                     "isolate", "layout"))
    args = ap.parse_args()
    require(re.fullmatch("rw[a-zA-Z0-9_-]{1,45}", args.run), "Test run name")
    file = ROOT / "reports/runs" / f"controlled-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf8") as out:
        test = Controlled(args, out)
        with test.cad:
            if args.case in ("attributes", "isolate"):
                run_blocks(ControlledBlocks(test), args.case)
            elif args.case == "layout":
                layout(test)
            else:
                getattr(test, args.case)()
            test.log("pass", args.case)
            print("PASS", args.case, flush=True)
