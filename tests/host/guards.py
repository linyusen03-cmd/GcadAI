"""Additional M2 host checks. Only PID/session-bound fixtures in the current Lab run."""
import argparse
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from geometry import Geometry
from mdi import ROOT, require
from gcadai import GcadError, make_request
from gcadai.operations import Operations


class Guards(Geometry):
    def readonly(self):
        a, _ = self.expect("A", empty=True)
        self.command("openreadonly", "B", "B")
        s = self.cad.rebind_current(self.path("B"))
        self.log("read-only", s)
        active = s["active"]
        target = active["target"]
        require(active["isReadOnly"] and not active["writeEnabled"] and active["dbmod"] == 0,
                "Wrong native read-only state")
        independent = self.lab("status")["model"]
        ops = Operations(self.cad, self.path("B"))
        row, = ops.read("query_entities")["result"]["entities"]
        require(independent["readOnly"] and row["layer"] == "M2_B" and
                independent["entities"][0]["handle"] == row["handle"], "Read-only marker")
        self.log("observed", row)
        self.reject(make_request("validate", target=target, coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                                 operations=[dict(id="probe", op="line", start=[1, 2, 0], end=[4, 5, 0], layer="0")]),
                    {"READ_ONLY"})
        require(self.lab("status")["model"] == independent, "Read-only model changed")
        self.command("close", "B", "A")
        new, _ = self.expect("A", empty=True)
        require(new["documentId"] == a["documentId"] and new["activationId"] != a["activationId"], "Old lease")

    def abort(self):
        self.begin()
        probe = self.lab("abort", "A")
        self.log("aborted", probe)
        page = self.check_changes()
        require(probe["countBefore"] == probe["countAfter"] == self.count() == 0 and
                len(set(probe["transientHandles"])) == 2 and probe["aborted"] and not probe["committed"],
                "Transient entities survived")
        require(not page["changes"] and self.state()["active"]["writeEnabled"], "False change or locked client")
        print("Abort", probe["transientHandles"], "DBMOD", probe["dbmodBefore"], probe["dbmodAfter"])

    def selections(self):
        self.begin()
        # T07 uses two asymmetric polylines. The first is open, the second closed.
        specs = [dict(type="Polyline", layer="0", vertices=pts, closed=bool(i))
                 for i, pts in enumerate([[[100, 100, 0], [600, 100, 0], [850, 400, 0]],
                                          [[1050, 200, 0], [1600, 200, 0], [1320, 550, 0]]])]
        ref, created = self.batch("create_entities_batch", {"entities": specs})
        self.log("created", {"ref": ref, "handles": created["handles"]})
        self.preselection()

    def preselection(self):
        a = self.state()["active"]
        self.target = a["target"]
        rows = self.read("query_entities")["entities"]
        require(len(rows) == 2 and all(x["type"] == "Polyline" and x["layer"] == "0" for x in rows),
                "Need the two A polylines")
        handles = sorted(r["handle"] for r in rows)
        empty = self.lab("inspectselection", "A")
        require(not empty["count"] and not self.read("get_selection")["count"], "Pre-existing selection")
        first = self.lab("pickfirst", "A")
        require(first["handles"] == handles, "Lab selection mismatch")
        self.log("selected", first)
        page = self.read("get_selection", fields=["handle"], limit=1)
        self.log("first_page", page)
        require(page["count"] == 2 and page["next_offset"] == 1, "Wrong selection size")
        next_args = dict(fields=["handle"], offset=1, limit=1, selection_id=page["selection_id"])
        tail = self.read("get_selection", **next_args)
        self.log("second_page", tail)
        require(sorted(r["handle"] for r in page["entities"] + tail["entities"]) == handles,
                "Selected objects differ")
        by_id = self.read("query_entities", handles=handles + ["7FFFFFFF"], fields=["handle"])
        self.log("missing", by_id)
        require(by_id["missing_in_space"] == ["7FFFFFFF"] and by_id["count"] == 2, "Missing handle handling")
        for window, expected in (([2, 3, 1, 0], "BAD_WINDOW"), ([0, 0, 1800, 700], "OK")):
            result = self.cad.send(make_request("preview", target=self.target, window=window,
                                                coordinates=dict(frame="WCS", unit="mm", angleUnit="deg")), timeout=90)
            self.log("preview_result", result)
            state = self.lab("inspectselection", "A")
            self.log("post_preview", state)
            require(result["code"] == expected and not result["saved"], f"Preview {result['code']}")
            require(state == first and rows == self.read("query_entities")["entities"], "Selection or view changed")
        require(self.lab("clearfirst", "A") == empty, "Failed to restore previous state")
        try:
            self.read("get_selection", **next_args)
        except GcadError as err:
            self.log("stale", err.response)
            require(err.response["code"] == "STALE_SELECTION", "Unexpected cursor error")
        else:
            raise RuntimeError("Stale selection was accepted")

    def blocks(self):
        path = self.path("E")
        s = self.cad.current(path)["active"]
        audit = self.lab("audit", "E")
        require(audit["count"] == 1002 and audit["attributeCount"] == 1000, "Need E baseline")
        ops = Operations(self.cad, path)
        first = audit["rows"][0]["handle"]
        nested = audit["paths"][0]["path"][0]

        def check(name, mode, rect, expected):
            result = ops.read("query_entities", dict(block_names=[name], types=["BlockReference"],
                              fields=["handle", "name", "position"], window=rect, window_mode=mode))["result"]
            self.log("window", {"name": name, "mode": mode, "window": rect, "result": result})
            require(result["count"] == len(expected) and sorted(e["handle"] for e in result["entities"]) == expected,
                    f"Window did not match {expected}")

        check("M24_TAGGED", "within", [-10, -5, 75, 22], [first])
        check("M24_TAGGED", "crossing", [19, -1, 21, 0.1], [first])
        check("M24_TAGGED", "within", [19, -1, 21, 0.1], [])
        check("M24_TAGGED", "crossing", [38, 4, 39, 5], [])
        check("M24_OUTER", "crossing", [457, 1023, 463, 1025], [nested])
        check("M24_OUTER", "within", [420, 960, 560, 1060], [nested])
        require(self.cad.current(path)["active"] == s, "Read changed E")

    def layer_updates(self):
        path = self.path("B")
        state = self.cad.current(path)
        target = state["active"]["target"]
        require(state["active"]["writeEnabled"] and not state["active"]["isReadOnly"], "Need writable B")
        baseline = self.lab("status")["model"]
        marker, = baseline["entities"]
        require(marker["layer"] == "M2_B" and marker["feature"] == {"start": [2000, 0, 0], "end": [2000, 500, 0]},
                "Unexpected B")

        def table():
            rows = Operations(self.cad, path).read("get_layers")["result"]["layers"]
            return {r["name"]: r for r in rows}

        def args(t, patch, name="M2_B"):
            return {"layer_updates": [dict(name=name, handle=t[name]["handle"], before=t[name], set=patch)]}

        original = table()
        self.log("original", original)
        require(set(original) == {"0", "M2_B"} and not original["M2_B"]["off"], "Unrecognized layers")
        invalid = args(original, {"color_index": 2})
        invalid["layer_updates"][0]["before"] = {**original["M2_B"], "description": "stale"}
        for payload, code in ((args(original, {"off": True}, "0"), "PROTECTED_LAYER"), (invalid, "STALE_LAYER")):
            try:
                Operations(self.cad, path).validate("update_layers_batch", payload)
            except GcadError as err:
                self.log("rejected", err.response)
                require(err.response["code"] == code, f"Unexpected error {err.response['code']}")
            else:
                raise RuntimeError("Layer change was not rejected")

        def change(patch, *, reverse):
            ops = Operations(self.cad, path)
            before = table()
            plan = ops.validate("update_layers_batch", args(before, patch))
            self.log("preview", plan)
            preview = plan["preview"]
            expected = {**before["M2_B"], **patch}
            require(preview["impact_count"] == 1 and preview["affected_count"] == 1
                    and preview["impact"]["by_layer"]["M2_B"]["affected"] == [marker["handle"]]
                    and preview["layers"][0]["after"] == expected and before == table(), "Scope or preview mismatch")
            ref = uuid4().hex
            self.log("pending", {"target": target, "id": ref, "patch": patch})

            def check(reply):
                self.log("commit", reply)
                after = table()
                self.log("after", after)
                require(reply["committed"] and not reply["saved"] and reply["data"]["verified"]
                        and reply["data"]["changed"] and after == {**before, "M2_B": expected},
                        "Layer change mismatch")
                require(self.lab("status")["model"]["entities"] == [marker], "Underlying geometry changed")

            require(ops.apply(plan["validationId"], request_id=ref, verify=check)["ok"], f"Check request {ref}")
            if reverse:
                require(self.cad.current(path)["undoableRequestId"] == ref, "Undo lease expired")
                undo = self.cad.send(make_request("undo", target=target, referenceId=ref))
                self.log("undo", undo)
                require(undo["ok"] and undo["data"]["verified"] and before == table(), "Layer undo failed")

        change({"color_index": 3, "linetype": "Continuous", "lineweight": 25, "plottable": False}, reverse=True)
        change({"off": True}, reverse=False)
        change({"off": False}, reverse=True)
        change({"off": False}, reverse=False)
        require(table() == original, "Layer state not restored")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("case", choices=("readonly", "abort", "selections", "preselection", "blocks", "layer_updates"))
    options = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", options.run), "Invalid run")
    report = ROOT / "reports/runs" / f"guards-{options.run}-{options.case}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf-8") as log:
        test = Guards(options.run, options.pid, options.session, log)
        with test.cad:
            test.cad.timeout = 90
            getattr(test, options.case)()
            test.log("pass", options.case)
    print("PASS", options.case)
