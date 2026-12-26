"""Isolated 2026 host checks around real transactions. No CAD launch, save or file overwrite."""

import argparse
import json
import math
from pathlib import Path
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from mdi import Case, require
from gcadai import GcadError, make_request
from gcadai.operations import Operations


class Geometry(Case):
    def begin(self):
        self.cad.timeout = 120
        self.target, _ = self.expect("A", empty=True)
        self.cursor = self.cad.call("subscribe", target=self.target)["sequence"]
        self.log("catalog", self.read("catalog"))
        self.log("initial", self.read("get_layers"))
        require(self.state()["active"]["writeEnabled"], "Write not granted")

    def state(self):
        return self.cad.current(self.path("A"))

    def read(self, method, **fields):
        return Operations(self.cad, self.path("A")).read(method, fields)["result"]

    def count(self):
        return self.read("query_entities", count_only=True)["count"]

    def check_changes(self, *, limit=1000):
        page = self.cad.call("changes", target=self.target, since=self.cursor)
        self.log("changes", page)
        self.cursor = page["sequence"]
        print("Changes", self.cursor, page["reason"], [len(b["objects"]) for b in page["changes"]])
        if page["requiresReread"]:
            require(not page["changes"], "A gap must not masquerade as a partial snapshot")
        else:
            require(sum(len(b["objects"]) for b in page["changes"]) <= limit, "Unexpected events")
        return page

    def batch(self, method, args):
        state = self.state()
        require(state["active"]["target"] == self.target and state["active"]["writeEnabled"], "Wrong target")
        initial = self.count()
        ops = Operations(self.cad, self.path("A"))
        started = time.monotonic()
        preview = ops.validate(method, args)
        elapsed = time.monotonic() - started
        self.log("preview", dict(result=preview, seconds=elapsed))
        require(self.count() == initial and preview["preview"]["dry_run"], "Preview changed drawing")
        require(self.state()["active"] == state["active"], "Preview changed active state")
        request_id = uuid4().hex
        self.log("pending", dict(id=request_id, method=method, target=self.target))
        started = time.monotonic()
        r = ops.apply(preview["validationId"], request_id=request_id)
        elapsed = time.monotonic() - started
        self.log("commit", dict(result=r, seconds=elapsed))
        require(r["ok"] and r["committed"] and not r["saved"] and r["data"]["verified"],
                f"{r['code']} {r['message']}")
        require(self.state()["active"]["dbmod"] & 1, "Missing unsaved state")
        receipt = r["data"]["receipt"]
        print(method, receipt["affected_count"], request_id, f"{elapsed:.3f}s", flush=True)
        return request_id, receipt

    def undo(self, ref):
        state = self.state()
        require(state["undoableRequestId"] == ref and state["active"]["target"] == self.target,
                "No exact undo lease")
        r = self.cad.send(make_request("undo", target=self.target, referenceId=ref))
        self.log("undo", r)
        require(r["ok"] and r["data"]["undone"] and r["data"]["verified"], f"{r['code']} {r['message']}")

    def circles(self):
        self.begin()
        rows = [{"type": "Circle", "layer": "0", "center": [500 * (i % 10), 500 * (i // 10), 0],
                 "radius": 100 + i % 3 * 10} for i in range(100)]
        create, result = self.batch("create_entities_batch", {"entities": rows})
        handles = result["handles"]
        require(len(set(handles)) == 100 and self.count() == 100, "Create count")
        initial_delta = self.check_changes()
        stats = self.read("query_entities", types=["Circle"],
                          stats={"field": "radius", "range": [100, 110], "sample_limit": 3})
        self.log("stats", stats)
        numbers = stats["stats"]
        require(numbers["valid"] == 100 and numbers["outside"] == 33 and numbers["sum"] == 10990
                and len(numbers["exceptions"]) == 3 and numbers["omitted"] == 30, "Native stats mismatch")
        match = self.read("query_entities", fields=["center", "radius", "etag", "layer"], limit=100)
        baseline = {row["handle"]: row for row in match["entities"]}
        self.log("original", match)
        native = self.lab("status")["model"]
        require(native["count"] == 100 and all(
            e["feature"]["radius"] == baseline[e["handle"]]["radius"] and
            e["feature"]["center"] == baseline[e["handle"]]["center"] for e in native["entities"]), "Independent read")
        checks = [{"handle": h, "expect": row} for h, row in zip(handles, rows, strict=True)]
        verify = self.read("verify_entities", checks=checks, failures_only=True)
        self.log("verify", verify)
        require(verify["passed"] == 100 and not verify["results"], "Native verification")
        pinned = Operations(self.cad, self.path("A"))
        selected = [{"handle": h, "etag": baseline[h]["etag"], "set": {"radius": 125}} for h in handles]
        changed, receipt = self.batch("update_entities_batch", dict(updates=selected))
        require(set(receipt["handles"]) == set(handles), "Updated other objects")
        delta = self.check_changes()
        stale = None
        try:
            pinned.read("query_entities", {"count_only": True})
        except GcadError as exc:
            stale = exc.response
        self.log("stale", stale)
        require(stale and stale["code"] == "STALE_READ", "Old page accepted")
        records = self.read("query_entities", fields=["center", "radius", "layer"], limit=100)
        require(len(records["entities"]) == 100 and all(
            row["radius"] == 125 and row["center"] == baseline[row["handle"]]["center"]
            for row in records["entities"]), "Update changed geometry")
        self.undo(changed)
        undone = self.check_changes()
        after = self.read("query_entities", fields=["center", "radius", "etag", "layer"], limit=100)
        self.log("restored", after)
        require(after == match and self.lab("status")["model"]["entities"] == native["entities"], "U mismatch")
        for snapshot, label in [(initial_delta, "added"), (delta, "modified"), (undone, "modified")]:
            if not snapshot["requiresReread"]:
                items = [e for b in snapshot["changes"] for e in b["objects"]]
                require({r["handle"] for r in items} == set(handles) and
                        all(r["kind"] == label for r in items), "Incorrect delta")
        print("100 circles, radius sum 10990, 33 outside, old page rejected, U restored 100")

    def shapes(self):
        self.begin()
        entities = [
            dict(type="Line", start=[100, 100, 0], end=[400, 400, 0]),
            dict(type="Circle", center=[900, 380, 0], radius=140),
            dict(type="Arc", center=[1500, 200, 0], radius=180, start_angle=0, end_angle=90),
            dict(type="Polyline", vertices=[[0, 800, 0], [400, 800, 0], [400, 1100, 0]],
                 closed=False, bulges=[0, 0, 0]),
            dict(type="Polyline", vertices=[[700, 800, 0], [1200, 800, 0], [1200, 1100, 0], [700, 1100, 0]],
                 closed=True),
            dict(type="Text", position=[100, 1300, 0], text="GcadAI 2026", height=55, text_style="Standard"),
            dict(type="MText", position=[850, 1350, 0], contents="M2\\P2026", height=50,
                 width=350, text_style="Standard"),
        ]
        batch = [{**item, "layer": "0"} for item in entities]
        ref, receipt = self.batch("create_entities_batch", {"entities": batch})
        q = self.read("query_entities", summary=True, limit=100)
        self.log("geometry", q)
        by_handle = {e["handle"]: e for e in q["entities"]}
        rows = [by_handle[h] for h in receipt["handles"]]
        require([e["type"] for e in rows] == [e["type"] for e in batch], "Wrong native type")
        require(math.isclose(rows[2]["end_angle"], 90) and math.isclose(rows[4]["area"], 150000),
                "Angle or area mismatch")
        for args, count in [
            (dict(types=["Line"], window=[100, 300, 130, 340], window_mode="crossing"), 0),
            (dict(types=["Line"], window=[200, 220, 300, 410], window_mode="crossing"), 1),
            (dict(types=["Line"], window=[200, 220, 300, 410], window_mode="within"), 0),
            (dict(types=["Circle"], window=[890, 370, 910, 390], window_mode="crossing"), 0),
            (dict(types=["Circle"], window=[750, 230, 1050, 530], window_mode="within"), 1),
        ]:
            filtered = self.read("query_entities", **args)
            self.log("window", {"args": args, "result": filtered})
            require(filtered["count"] == count, "Window mismatch")
        self.undo(ref)
        self.expect("A", empty=True)

    def transforms(self):
        self.target, native = self.expect("A")
        baseline = self.read("query_entities", limit=128)
        items = {tuple(row["center"]): row for row in baseline["entities"] if row["type"] == "Circle"}
        require(len(items) == len(native) == 100, "Run circles first")

        def target(x):
            e = items[(x, 0, 0)]
            return [{"handle": e["handle"], "etag": e["etag"]}]

        cases = [
            dict(op="move", targets=target(0), delta=[125, -1000, 0]),
            dict(op="copy", targets=target(500), delta=[70, -500, 0]),
            dict(op="rotate", targets=target(1000), center=[0, 0, 0], angle=270),
            dict(op="scale", targets=target(1500), center=[1500, 0, 0], factor=1.5),
            dict(op="offset", targets=target(2000), distance=30),
            dict(op="mirror", targets=target(2500), start=[0, 0, 0], end=[0, 1000, 0]),
            dict(op="array_rect", targets=target(3000), rows=1, columns=3, column_spacing=200),
            dict(op="array_polar", targets=target(3500), count=3, center=[3000, 0, 0], angle=180),
        ]
        for rejected in (dict(op="offset", targets=target(0), distance=-100),
                         dict(op="array_rect", targets=target(0), rows=101, columns=100,
                              row_spacing=10, column_spacing=10)):
            try:
                Operations(self.cad, self.path("A")).validate("update_entities_batch", {"operations": [rejected]})
            except GcadError as error:
                self.log("limit", error.response)
                require(error.response["committed"] is False and error.response["code"] in
                        ("INVALID_PARAMS", "BATCH_LIMIT"), f"Guard rejected for a different reason: {error}")
            else:
                raise ValueError("Expected invalid geometry to be rejected")
        require(self.read("query_entities", limit=128) == baseline, "Unexpected preview change")
        ref, response = self.batch("update_entities_batch", dict(operations=cases))
        result = self.read("query_entities", limit=128)
        self.log("transformed", result)
        require(result["count"] == 107 and len(response["changed_handles"]) == 3 and
                len(response["created_handles"]) == 7, "Wrong transform counts")
        want = [(125, -1000, 100), (570, -500, 110), (0, -1000, 120), (1500, 0, 150),
                (2000, 0, 140), (-2500, 0, 120), (3200, 0, 100), (3400, 0, 100),
                (3000, 500, 110), (2500, 0, 110)]
        native = self.lab("status")["model"]
        for x, y, radius in want:
            require(any(math.dist(e["feature"]["center"], [x, y, 0]) < 1e-7 and
                        abs(e["feature"]["radius"] - radius) < 1e-7
                        for e in native["entities"] if e["handle"] in response["handles"]), f"{x} {y} {radius}")
        untouched = {x["handle"]: x for x in baseline["entities"] if x["handle"] not in response["changed_handles"]}
        require(all(r == untouched[r["handle"]] for r in result["entities"] if r["handle"] in untouched),
                "Non-target changed")
        self.undo(ref)
        require(self.read("query_entities", limit=128) == baseline, "Restoration mismatch")

    def layers(self):
        self.begin()
        old = self.read("get_layers")
        payload = {"new_layers": [{"name": "M2-试验", "color_index": 3, "linetype": "Continuous"}]}
        ref, _ = self.batch("create_layers_batch", payload)
        layers = self.read("get_layers")
        self.log("layers", layers)
        require(layers["count"] == old["count"]+1 and any(
            row["name"] == "M2-试验" and row["color_index"] == 3 and not row["current"]
            for row in layers["layers"]), "Wrong layer")
        self.undo(ref)
        require(self.read("get_layers") == old, "Layer undo failed")


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", required=True, type=int)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=["layers", "shapes", "circles", "transforms"])
    args = ap.parse_args()
    require(args.run.isascii() and args.run.replace("-", "").replace("_", "").isalnum(), "Invalid run")
    file = ROOT / "reports" / "runs" / f"geometry-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf-8") as out:
        case = Geometry(args.run, args.pid, args.session, out)
        with case.cad:
            getattr(case, args.case)()
            case.log("pass", args.case)
    print("PASS", args.case)


if __name__ == "__main__":
    main()
