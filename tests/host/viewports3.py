"""O03. Exercise one locked floating viewport in the registered M3 Lab C paper fixture."""

import argparse
from hashlib import sha256
import json
import math
from pathlib import Path
import re
import subprocess
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
WINDOWS = {"M3-01": (0, 420, 297), "M3-02": (600, 297, 420)}


def require(value, reason):
    if not value:
        raise RuntimeError(reason)


def exercise(args, stream, plot_check=None):
    base = ROOT / "sandbox/m2" / args.run
    path = base / "C/同名测试.dwg"
    first = base / "A/同名测试.dwg"
    ready = json.loads((base / "lab/ready.json").read_text("utf8"))
    trial = json.loads((base / "start.json").read_text("utf8"))
    require(base.resolve(strict=True) == base and ready["pid"] == args.pid == trial["pid"] and trial["controlled"]
            and trial["start"] == str(ready["startTicks"]), "Wrong trial process")
    executable, = (base / "clients").glob("*/gcadai.exe")
    require(executable.resolve(strict=True) == executable, "Redirected client")
    sys.path.insert(0, str(executable.parent / "src/gcadai-python"))
    from gcadai import Client, GcadError, make_request
    from gcadai.operations import Operations

    def record(stage, data):
        print(json.dumps(dict(stage=stage, data=data), ensure_ascii=False, allow_nan=False), file=stream, flush=True)

    def digest():
        require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Unexpected C file")
        return sha256(path.read_bytes()).hexdigest().upper()

    checksum = path.with_suffix(".dwg.sha256").read_text("ascii")
    require(digest() == checksum, "Wrong fixture")

    model_plot = bool(plot_check and args.case == "model")

    def audit():
        cmd = [sys.executable, "-B", "-I", "-S", "-X", "utf8", str(ROOT / "tests/GcadAI.Lab/lab.py"),
               args.run, "auditviewports", "C"]
        p = subprocess.run(cmd, capture_output=True, encoding="utf8", timeout=25)
        require(p.stdout, p.stderr[-500:])
        response = json.loads(p.stdout)
        record("native", response)
        require(p.returncode == 0 and response["ok"], "Lab audit failed")
        data = response["result"]
        require(data["path"] == str(path) and (data["cvport"] != 1 if model_plot else data["cvport"] == 1)
                and len(data["pages"]) == 2, "Unexpected paper or model context")
        return data

    class Recorded(Client):
        def send(self, request, **opts):
            if request["action"] in ("validate", "apply", "undo"):
                record("request", request)
            result = super().send(request, **opts)
            if request["action"] in ("validate", "apply", "undo") or not result["ok"]:
                record("reply", result)
            return result

    with Recorded.connect(pid=args.pid, session_id=args.session, timeout=45) as cad:
        cap = cad.call("capabilities")
        record("capabilities", cap)
        require(cap["controlledWrite"] and not cap["autoSave"] and not cap["testPaths"] and not cap["sandboxOnly"]
                and cap["clientDirectory"] == str(executable.parent)
                and {"read_viewports", "update_viewport"} <= set(cap["methods"]), "Wrong edition")
        initial = cad.current(path)
        record("binding", initial)
        target = initial["active"]["target"]
        require(initial["pluginVersion"] == trial["version"] and target["space"] == ("model" if model_plot else "layout")
                and {r["path"] for r in initial["documents"]} == {str(first), str(path)}, "Foreign documents")

        def state():
            s = cad.current(path)
            a = s["active"]
            require(a["target"] == target and a.get("layout") == initial["active"].get("layout")
                    and a["unit"] == "mm" and not a["isReadOnly"] and a["cmdActive"] == 0
                    and not s["blocked"] and not s["pendingWriteId"] and not s["dispatchStalled"], "Lost binding")
            return a

        def read():
            data = Operations(cad, path).read("read_viewports")["result"]
            record("read", data)
            require(data["document_id"] == target["documentId"] and data["space"] == initial["active"]["layout"],
                    "Wrong layout")
            return data

        def frame(area, code, paper):
            offset, w, h = WINDOWS[code]
            x = 0 if paper else offset
            objects = area["objects"]
            tags = [o["shape"] for o in objects if o["shape"].get("text") == code]
            vertices = [[x, 0, 0], [x + w, 0, 0], [x + w, h, 0], [x, h, 0]]
            require(len(tags) == 1 and tags[0]["position"] == [x + 14, 10, 0]
                    and sum(o["shape"].get("vertices") == vertices and o["shape"]["closed"] for o in objects) == 1
                    and {1, 3} <= {o["color"] for o in objects if o["type"] == "Line"}, "Unexpected A3 frame")

        before = audit()
        pages = dict(zip((True, False), before["pages"], strict=True))
        for key, code in ((True, "M3-01"), (False, "M3-02")):
            frame(before["model"], code, False)
            frame(pages[key], code, True)
        if model_plot:
            require(before["model"]["active"] and not any(p["active"] for p in pages.values()), "Not model space")
        else:
            require(pages[True]["active"] and before["current"] == pages[True]["name"] == state()["layout"],
                    "Wrong active sheet")
        if plot_check:
            plot_check(args, path, lambda: Operations(cad, path), state, audit, pages, before, record, GcadError)
            require(digest() == checksum, "Source file changed")
            return
        data = read()
        require(data["layout_handle"] == pages[True]["handle"] and len(data["viewports"]) == 2, "Topology")
        main, = (v for v in data["viewports"] if v["primary"])
        vp, = (v for v in data["viewports"] if not v["primary"])
        require(main["number"] == 1 and vp["number"] > 1 and vp["on"] and vp["locked"] != args.unlocked
                and vp["view_center"] == [210, 148.5] and math.isclose(vp["custom_scale"], 0.7), "Fixture viewport")
        native = {o["handle"]: o["shape"] for o in pages[True]["objects"] if o["type"] == "Viewport"}
        require(all(all(row[k] == v for k, v in native[row["handle"]].items()) for row in (main, vp)),
                "Independent initial viewport mismatch")
        title, = (o["handle"] for o in pages[True]["objects"] if o["shape"].get("text") == "M3-01")
        edits = dict(view_center=[220, 145], custom_scale=0.8)
        payload = dict(layout_handle=data["layout_handle"], topology_etag=data["topology_etag"],
                       handle=vp["handle"], etag=vp["etag"], sheet=dict(code="M3-01", title_handle=title),
                       before={k: vp[k] for k in ("view_center", "custom_scale", "locked")}, set=edits)

        def reject(code, **override):
            prior = state()
            try:
                Operations(cad, path).validate("update_viewport", dict(payload, **override))
            except GcadError as exc:
                require(exc.response["code"] == code and exc.response["committed"] is False, str(exc))
            else:
                raise RuntimeError("Unsafe viewport plan accepted")
            require(prior == state() and read() == data, "Rejected request changed viewport")

        reject("WRONG_SHEET", sheet=dict(code="M3-02", title_handle=title))
        reject("PRIMARY_VIEWPORT", handle=main["handle"], etag=main["etag"])
        reject("VIEWPORT_TOPOLOGY", layout_handle=pages[False]["handle"])
        reject("VIEWPORT_TOPOLOGY", topology_etag="0" * 64)
        reject("STALE_VIEWPORT", before=dict(payload["before"], locked=not vp["locked"]))
        reject("INVALID_PARAMS", set=dict(edits, custom_scale=0))
        reject("PROTECTED_VIEWPORT", set=dict(edits, center=[211, 156, 1]))
        op = Operations(cad, path)
        plan = op.validate("update_viewport", payload)
        preview = plan["preview"]
        require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == 1
                and preview["handle"] == vp["handle"] and audit() == before, "Validation changed sheets")
        ref = uuid4().hex

        def check(reply):
            record("commit", reply)
            receipt = reply["data"]["receipt"]
            require(reply["committed"] and not reply["saved"] and reply["data"]["verified"]
                    and receipt["plan_id"] == plan["validationId"] and receipt["lock_restored"]
                    and receipt["handles"] == [vp["handle"]], "Receipt mismatch")
            current = read()
            after = audit()
            changed = {p["active"]: p for p in after["pages"]}
            require(after["dbmod"] & 5 and after["dbmod"] == receipt["dbmod_after"] and
                    receipt["dbmod_before"] == before["dbmod"] and after["model"] == before["model"] and changed[False] == pages[False]
                    and after["current"] == before["current"] and current["topology_etag"] == data["topology_etag"],
                    "Non-target sheet, model or layout changed")
            new, = (v for v in current["viewports"] if v["handle"] == vp["handle"])
            require(new["etag"] == receipt["after_etag"] != vp["etag"] and new["locked"] == vp["locked"]
                    and new["center"] == vp["center"] and new["view_center"] == edits["view_center"]
                    and preview["sheet"] == receipt["sheet"] == payload["sheet"]
                    and math.isclose(new["custom_scale"], 0.8)
                    and math.isclose(new["view_height"], vp["height"] / 0.8), "Viewport or lock drift")
            actual = {o["handle"]: o for o in changed[True]["objects"]}
            require(len(actual) == len(pages[True]["objects"]), "Paper object count changed")
            for item in pages[True]["objects"]:
                if item["handle"] != vp["handle"]:
                    require(item == actual[item["handle"]], "Unselected paper object changed")
                    continue
                row = actual[vp["handle"]]["shape"]
                require(all(row[k] == new[k] for k in row) and all(row[k] == v for k, v in item["shape"].items()
                        if k not in ("view_center", "view_height", "custom_scale")), "Independent mismatch")

        result = op.apply(plan["validationId"], request_id=ref, verify=check)
        require(result["ok"] and not result.get("replayed") and cad.current(path)["undoableRequestId"] == ref,
                "No undo permission")

        def restored(reply):
            now = audit()
            require(reply["data"]["undone"] and reply["data"]["verified"] and read() == data
                    and now["pages"] == before["pages"] and now["model"] == before["model"], "Undo mismatch")

        reply = cad.send(make_request("undo", target=target, referenceId=ref), verify=restored)
        require(reply["ok"] and not reply.get("replayed") and digest() == checksum, "Undo or disk mismatch")
        record("pass", dict(final=state(), sheet="M3-01", untouched="M3-02", handle=vp["handle"], sha256=checksum))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--unlocked", action="store_true")
    args = parser.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", args.run), "Dedicated M3 trial required")
    output = ROOT / "reports/runs" / f"viewports3-{args.run}-{uuid4().hex}.jsonl"
    print(output, flush=True)
    with output.open("x", encoding="utf-8") as f:
        exercise(args, f)
    print("PASS O03")
