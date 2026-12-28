"""Receive native input on the dedicated A drawing. Never synthesize UI events or reuse results."""
import argparse
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import Case, ROOT, make_request, require
from gcadai.operations import Operations

sys.path.insert(0, str(ROOT / "examples/python"))
from parametric_frame import Frame, create_group


class InputFrame(Case):
    def ask(self, kind, label, **options):
        if self.run.startswith("m3"):
            label = {"输入左柱脚": "第4步 左柱脚输入 100,100 回车", "输入柱高": "第4步 柱高输入 3000 回车",
                     "取消本次选择": "第5步 按一次 Esc 取消选择", "选择两条线": "第6步 输入 ALL 回车 再回车结束"}.get(label, label)
            if options.get("second_message") == "M2验收·输入右柱脚":
                options["second_message"] = "第4步 右柱脚输入 @5000,0 回车"
        prefix = "M3验收·" if self.run.startswith("m3") else "M2验收·"
        request = make_request("prompt", target=self.target, kind=kind,
                               options={"message": prefix + label, "timeout_ms": 150000, **options})
        self.log("input", request)
        reply = self.cad.send(request, timeout=180)
        self.log("response", reply)
        print(kind, reply["code"], reply.get("data"), flush=True)
        require(not reply["committed"] and not reply["saved"], "Input had side effects")
        require(self.cad.current(self.path("A"))["active"]["target"] == self.target, "Reactivated")
        return reply

    def value(self, *args, **kwargs):
        result = self.ask(*args, **kwargs)
        require(result["ok"] and not result["data"]["used_default"], "Explicit input required")
        return result["data"]["value"]

    def execute(self, case):
        path = self.path("A")
        before = self.cad.current(path)["active"]
        self.target = before["target"]
        require(before["unit"] == "mm" and before["writeEnabled"] and before["cmdActive"] == 0,
                "Only the dedicated writable A in millimeters")
        ops = Operations(self.cad, path)
        rows = ops.read("query_entities")["result"]["entities"]
        self.log("initial", rows)
        if case in ("entity", "selection", "cancel_selection"):
            if case == "cancel_selection":
                require(2 <= len(rows) <= 128 and sum(r["type"] == "Polyline" for r in rows) >= 2,
                        "Need multiple polylines in this isolated A fixture")
            else:
                require(len(rows) == 2 and all(r["type"] in ("Polyline", "Line") and r["layer"] == "0"
                                               for r in rows), "Need synthetic pair")
            require(not ops.read("get_selection")["result"]["count"], "Clear the Lab selection first")
            if case == "cancel_selection":
                answer = self.ask("selection", "取消本次选择", min=2, max=2)
                require(answer["code"] == "CANCELLED", "Expected cancellation")
                require(not Operations(self.cad, path).read("get_selection")["result"]["count"],
                        "Residual selection after cancellation")
            elif case == "entity":
                require(self.value("entity", "单选第一条线") == rows[0]["handle"], "Unexpected selection")
            else:
                selected = self.value("selection", "选择两条线", min=2, max=2)
                require(set(selected) == {r["handle"] for r in rows}, "Unexpected set")
        else:
            require(not rows and not self.lab("status")["model"]["count"], "Need empty A")
            if case == "range":
                answer = self.ask("real", "输入越界柱高", min=1, max=10000)
                require(answer["code"] == "OUT_OF_RANGE", "Expected rejection")
            else:
                left, right = self.value("two_points", "输入左柱脚", second_message="M2验收·输入右柱脚")
                height = self.value("real", "输入柱高", min=1, max=10000)
                require([left, right, height] == [[100, 100, 0], [5100, 100, 0], 3000], "Unexpected fixture")
                self.roundtrip(ops, path, left, right, height)
        current = self.cad.current(path)["active"]
        require(current["target"] == self.target and current["cmdActive"] == 0 and
                (case == "frame" or current["dbmod"] == before["dbmod"]), "Input changed document state")
        require(Operations(self.cad, path).read("query_entities")["result"]["entities"] == rows,
                "Unexpected drawing contents")
        self.log("pass", case)

    def roundtrip(self, ops, path, left, right, height):
        style = next(s for s in ops.read("catalog")["result"]["dimension_details"] if s["current"])
        require(style["linear_factor"] == 1 and style["text_height"] > 0, "Check dimension style")
        frame = Frame(span=right[0] - left[0], x=left[0], y=left[1], z=left[2], right_height=height)
        group = create_group(frame, style=style["name"], dim_scale=125 / style["text_height"])
        specs = [m["entity"] for m in group["members"]]
        plan = ops.validate("create_entities_batch", {"entities": specs})
        self.log("plan", plan)
        require(plan["preview"]["affected_count"] == 4 and not self.lab("status")["model"]["count"],
                "Preflight changed drawing")

        def verify(reply):
            self.log("receipt", reply)
            rows = Operations(self.cad, path).read("query_entities")["result"]["entities"]
            self.log("readback", rows)
            require(reply["committed"] and not reply["saved"] and reply["data"]["verified"] and len(rows) == 4,
                    "Commit state")
            for row, spec in zip(rows, specs):
                require(row["type"] == spec["type"] and row["layer"] == spec["layer"] and
                        row["start"] == spec["start"] and row["end"] == spec["end"], "Geometry")
            dim = rows[-1]
            require(dim["measurement"] == frame.span and dim["dim_style"] == style["name"] and
                    dim["dim_scale"] == specs[-1]["dim_scale"], "Native dimension")

        ref = uuid4().hex
        self.log("pending", {"requestId": ref, "target": self.target})
        result = ops.apply(plan["validationId"], request_id=ref, verify=verify)
        require(result["ok"], f"Inspect original request {ref}")
        native = self.lab("status")
        self.log("native", native)
        require(native["model"]["count"] == 4 and native["model"]["entities"][-1]["feature"]["value"] == 5000,
                "Independent measurement")
        require(self.cad.current(path)["undoableRequestId"] == ref, "Undo expired")
        undo = make_request("undo", referenceId=ref, target=self.target)
        self.log("undo_request", undo)
        result = self.cad.send(undo)
        self.log("undo", result)
        require(result["ok"] and result["data"]["verified"] and self.lab("status")["model"]["count"] == 0,
                "Undo not verified")


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", required=True, type=int)
    ap.add_argument("--session", required=True)
    ap.add_argument("case", choices=["frame", "range", "entity", "selection", "cancel_selection"])
    args = ap.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Invalid run")
    file = ROOT / "reports/runs" / f"input-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf-8") as stream:
        test = InputFrame(args.run, args.pid, args.session, stream)
        with test.cad:
            test.execute(args.case)
    print("PASS", args.case)
