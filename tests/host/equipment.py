"""P04: combine a device attribute, label and feeder in one transaction on the generated E copy."""

import argparse
from copy import deepcopy
from pathlib import Path
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from gcad_engineering.changes import preview_changes
from gcad_engineering.session import Drawing
from gcadai import make_request
from mdi import Case, require


class Equipment(Case):
    def start(self):
        self.target = self.cad.current(self.path("E"))["active"]["target"]
        require(self.state()["dbmod"] in (0, 1), "Check source before test")
        a = self.lab("audit", "E")
        require(a["count"] == 1002 and a["attributeCount"] == 1000 and len(a["paths"]) == 2, "Synthetic E only")
        by_id = {r["id"]: r for r in a["rows"]}
        require(all(by_id[f"ID-{i:04d}"]["keep"] == f"KEEP-{i:04d}" for i in range(1, 1001)), "Unexpected E data")
        self.device = by_id["ID-0001"]["handle"]
        self.original = self.read_all()

    def state(self):
        s = self.cad.current(self.path("E"))
        a = s["active"]
        require(s["sandboxOnly"] and a["writeEnabled"] and a["target"] == self.target and
                not a["isReadOnly"] and a["unit"] == "mm" and a["cmdActive"] == 0, "Permission or target changed")
        return a

    def read_all(self):
        rows = Drawing(self.cad, self.path("E")).entities(page_size=500)
        return {row["handle"]: row for row in rows}

    def create_baseline(self):
        devices = [
            {"type": "Text", "layer": "0", "position": [i * 100, -20, 0], "text_style": "Standard",
             "height": 4, "text": f"TX-00{i+1} 2000kVA"} for i in (0, 1)]
        cables = [
            {"type": "Polyline", "layer": "0", "closed": False,
             "vertices": [[x, 0, 0], [x, -40, 0], [x+30, -40, 0]]} for x in (0, 100)]
        d = Drawing(self.cad, self.path("E"))
        plan = d.validate("create_entities_batch", {"entities": devices+cables})
        self.log("setup", plan)
        require(self.read_all() == self.original and plan["preview"]["affected_count"] == 4, "Setup mismatch")
        self.state()
        reply = d.apply(plan["validationId"])
        self.log("setup-reply", reply)
        require(reply["ok"] and reply["committed"] and not reply["saved"], "Could not prepare E")
        label1, label2, feed1, feed2 = reply["data"]["receipt"]["handles"]
        self.base_rows = self.read_all()
        require(set(self.base_rows) == set(self.original) | {label1, label2, feed1, feed2} and
                all(self.base_rows[h] == v for h, v in self.original.items()), "Setup affected devices")
        self.label = label1
        self.feed = feed1
        self.log("setup-handles", {"equipment": self.device, "label": label1, "feed": feed1})
        self.log("before", [self.base_rows[h] for h in [self.device, label1, feed1]])

    def exercise(self):
        self.start()
        self.create_baseline()
        ops = Drawing(self.cad, self.path("E"))
        patch = [
            {"handle": self.device, "before": {"attributes": {"KEEP": "KEEP-0001"}},
             "after": {"attributes": {"KEEP": "TX-001-2500kVA"}}},
            {"handle": self.label, "before": {"text": "TX-001 2000kVA"}, "after": {"text": "TX-001 2500kVA"}},
            {"handle": self.feed, "before": {"vertices": [[0, 0, 0], [0, -40, 0], [30, -40, 0]]},
             "after": {"vertices": [[0, 0, 0], [0, -60, 0], [30, -60, 0]]}},
        ]
        scope = {item["handle"] for item in patch}
        plan = preview_changes(ops, patch, allowed_handles=scope)
        self.log("plan", {"changes": patch, "result": plan})
        require(plan["preview"]["affected_count"] == 3 and self.read_all() == self.base_rows, "Preflight drift")
        self.state()

        def verify(reply):
            require(set(reply["data"]["receipt"]["handles"]) == scope, "Target list changed")
            after = self.read_all()
            require(set(after) == set(self.base_rows) and {h for h in after if after[h] != self.base_rows[h]} == scope,
                    "Unrelated entities changed")
            expected = deepcopy(self.base_rows[self.device])
            for attr in expected["attributes"]:
                if attr["tag"] == "KEEP":
                    attr["text"] = patch[0]["after"]["attributes"]["KEEP"]
            for key, val in expected.items():
                if key != "etag":
                    require(after[self.device][key] == val, f"Wrong device field {key}")
            require(after[self.label]["text"] == patch[1]["after"]["text"] and
                    after[self.feed]["vertices"] == patch[2]["after"]["vertices"], "Link mismatch")
            self.log("after", {"unchanged": len(after) - len(scope), "rows": [after[h] for h in sorted(scope)]})

        ref = uuid4().hex
        self.log("pending", {"requestId": ref, "target": self.target})
        reply = ops.apply(plan["validationId"], request_id=ref, verify=verify)
        self.log("checked", reply)
        require(reply["ok"] and reply["committed"] and not reply["saved"], f"Stop and inspect {ref}")
        require(self.cad.current(self.path("E"))["undoableRequestId"] == ref, "Stale undo")
        undo = self.cad.send(make_request("undo", target=self.target, referenceId=ref))
        self.log("undo", undo)
        require(undo["ok"] and self.read_all() == self.base_rows, "Recovery mismatch")
        self.log("pass", {"targeted": 3, "restored": len(self.base_rows)})


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("action", choices=["exercise"])
    args = parser.parse_args()
    require(args.run.isascii() and args.run.replace("-", "").replace("_", "").isalnum(), "Run name")
    file = ROOT / "reports" / "runs" / f"equipment-{args.run}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf-8") as out:
        case = Equipment(args.run, args.pid, args.session, out)
        with case.cad:
            case.exercise()
    print("PASS P04")
