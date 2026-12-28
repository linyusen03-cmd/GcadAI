"""D05 Lab exercise. Read through a pinned v2 client. Never retry writes or save the DWG."""
import argparse
import json
from math import dist
from pathlib import Path
import re
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import ROOT, Case, require
from gcadai import Client
from gcadai.operations import Operations


class DimensionCase(Case):
    # Reuse the Lab transport and receipt writer with either v2 host configuration.
    def __init__(self, args, output):
        self.out = output
        self.run = args.run
        self.base = ROOT / "sandbox/m2" / args.run
        require(self.base.resolve(strict=True) == self.base, "Unexpected run directory")
        ready = json.loads((self.base / "lab/ready.json").read_text(encoding="utf-8"))
        require(ready["pid"] == args.pid, "Wrong Lab PID")
        self.cad = Client.connect(pid=args.pid, session_id=args.session)

    def check_target(self):
        data = self.cad.current(self.path("A"))
        active = data["active"]
        require(len(data["documents"]) == 1 and not data["blocked"] and data["pendingWriteId"] is None
                and active["target"]["space"] == "model" and active["cmdActive"] == 0
                and active["writeEnabled"] and active["unit"] == "mm" and not active["isReadOnly"],
                "Need the sole, idle, writable A")
        return active

    def exercise(self):
        initial = self.check_target()
        baseline = self.lab("status")
        require(initial["dbmod"] == baseline["model"]["dbmod"] == baseline["model"]["count"] == 0
                and baseline["opened"] == {"A": self.path("A")} and baseline["active"] == self.path("A"),
                "Need a fresh, empty A")
        steps = ("create", "bind", "near", "unbind", "near", "bind", "near", "start", "end")
        handles = None
        for stage, step in enumerate(steps, 1):
            self.check_target()
            reply = self.lab("dimprobe" + step, "A")
            require(reply["requested"] == stage, "Unexpected stage")
            deadline = time.monotonic() + 10
            while True:
                receipt = self.lab("dimprobestatus", "A")
                if not receipt["running"]:
                    break
                require(time.monotonic() < deadline, "Step unresolved. Inspect the original request")
                time.sleep(.15)
            self.check_target()
            observed = Operations(self.cad, self.path("A")).read("query_entities")["result"]["entities"]
            self.log("independent", {"stage": stage, "entities": observed})
            require(receipt["error"] is None and receipt["stage"] == stage, str(receipt))
            if handles is None:
                handles = receipt["handles"]
            rows = {row["handle"]: row for row in observed}
            require(len(rows) == len(observed) == 3 and receipt["handles"] == handles and set(handles) == set(rows),
                    "Object set changed")
            target, near, dim = (rows[key] for key in handles)
            x, y, z = receipt["center"]
            unit = receipt["unit"]

            def point(dx, dy):
                return [x + unit * dx, y + unit * dy, z]

            def verify(row, start, end):
                require(dist(row["start"], start) <= 1e-7 and dist(row["end"], end) <= 1e-7,
                        f"Wrong geometry at step {stage}, handle {row['handle']}")

            verify(target, point(-60 if stage >= 8 else -50, -12), point(70 if stage == 9 else 50, -12))
            verify(near, point(-55 if stage >= 7 else -50, 0), point(60 if stage >= 5 else 55 if stage >= 3 else 50, 0))
            if stage == 1:
                verify(dim, point(-50, 8), point(50, 8))
            elif stage <= 5:
                verify(dim, point(-50, 0), point(50 if stage == 2 else 55, 0))
            else:
                verify(dim, target["start"], target["end"])
            expected = (100, 100, 105, 105, 105, 100, 100, 110, 130)[stage-1] * unit
            require(abs(dim["measurement"] - expected) <= 1e-7, "Unexpected dimension value")
            print(stage, step, dim["measurement"], receipt["events"], flush=True)
        self.log("pass", {"steps": len(steps), "handles": handles, "saved": False})


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    options = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", options.run), "Invalid run name")
    log = ROOT / "reports/runs" / f"dimension-{options.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as stream:
        probe = DimensionCase(options, stream)
        with probe.cad:
            try:
                probe.exercise()
            except Exception as exc:
                probe.log("stop", str(exc))
                raise
