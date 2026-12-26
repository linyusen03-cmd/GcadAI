"""Run only on a disposable, named standards drawing under this project's validation folder."""
import argparse
from hashlib import sha256
import importlib.util
import json
from pathlib import Path
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
DIGEST = "7D2AF619B20BC6D750AA6D8F4C5230D14818594B0DBB15FA799E526DD3B19C4D"


def require(check, message):
    if not check:
        raise RuntimeError(message)


def run(args, stream):
    site = args.install.resolve(strict=True)
    folder = (ROOT / "artifacts/validation").resolve(strict=True)
    dwg = args.drawing.resolve(strict=True)
    require(site.parent == folder and site.name.startswith("controlled-") and
            dwg.parent.parent == folder and dwg.name == "普通图纸-受控读写.dwg" and dwg.stat().st_nlink == 1
            and sha256(dwg.read_bytes()).hexdigest().upper() == DIGEST, "Not a new disposable copy")
    require(sys.flags.isolated and sys.flags.no_site and importlib.util.find_spec("win32com") is None, "Use -I -S")
    sys.path.insert(0, str(site / "src/gcadai-python"))
    from gcadai import Client, GcadError, make_request
    from gcadai.operations import Operations

    def record(stage, value):
        stream.write(json.dumps({"stage": stage, "data": value}, ensure_ascii=False, allow_nan=False) + "\n")
        stream.flush()

    with Client.connect(pid=args.pid, session_id=args.session, timeout=45) as client:
        first = client.current(dwg)
        cap = client.call("capabilities")
        record("capabilities", cap)
        record("first", first)
        target = first["active"]["target"]
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["sandboxOnly"]
                and not cap["testPaths"] and not cap["autoSave"] and not first["active"]["dbmod"]
                and first["active"]["writeEnabled"] and first["active"]["documentCount"] == 1
                and first["active"]["unit"] == "mm" and first["activeDatabasePath"] == str(dwg), "Wrong drawing")
        require(not any(k in cap["methods"] for k in ("erase_markers", "update_shared_definition"))
                and "export_copy" not in cap["actions"], "Forbidden capability")

        def read():
            result = Operations(client, dwg).read("query_entities")["result"]
            require(result["next_offset"] is None, "Unexpected paging")
            return {r["handle"]: r for r in result["entities"]}

        initial = read()
        record("initial", initial)
        require(len(initial) == 7 and initial["2A8"]["end"] == [2000, 500, 0], "Wrong marker")
        for h in ("2AA", "2AC", "2AE"):
            try:
                Operations(client, dwg).validate("update_entities_batch", {
                    "updates": [{"handle": h, "etag": initial[h]["etag"], "set": {"color_index": 3}}]})
            except GcadError as exc:
                require(exc.response["code"] == "PROTECTED_LAYER", "Protection mismatch")
                record("protected", exc.response)
            else:
                raise RuntimeError("Unsafe layer write was accepted")

        def submit(method, payload, prior, verify):
            active = client.current(dwg)["active"]
            require(active["target"] == target and active["writeEnabled"] and not active["cmdActive"]
                    and not active["isReadOnly"] and active["unit"] == "mm", "Out of scope")
            op = Operations(client, dwg)
            plan = op.validate(method, payload)
            require(plan["preview"]["dry_run"] and not plan["preview"]["committed"] and
                    plan["preview"]["affected_count"] == 4 and read() == prior, "Unexpected plan")
            rid = uuid4().hex
            record("pending", {"requestId": rid, "plan": plan, "inputs": payload})
            print("pending", rid, flush=True)

            def check(response):
                current = read()
                record("actual", current)
                require(response["committed"] and not response["saved"] and response["data"]["verified"],
                        "Unverified operation")
                verify(current, response["data"]["receipt"]["handles"])

            result = op.apply(plan["validationId"], request_id=rid, verify=check)
            record("reply", result)
            require(result["ok"] and result["requestId"] == rid and client.current(dwg)["active"]["dbmod"] & 1,
                    "Check original request")
            return rid, result["data"]["receipt"]["handles"]

        specs = [
            dict(type="Line", layer="0", start=[7000, 0, 0], end=[7000, 2000, 0]),
            dict(type="Line", layer="0", start=[12000, 0, 0], end=[12000, 3000, 0]),
            dict(type="Line", layer="0", start=[7000, 2000, 0], end=[12000, 3000, 0]),
            dict(type="AlignedDimension", layer="0", start=[7000, 0, 0], end=[12000, 0, 0],
                 dim_line_point=[9500, -500, 0], dim_style="ISO-25", dim_scale=50)]

        def created(rows, handles):
            require(set(rows) - set(initial) == set(handles) and len(rows) == 11 and
                    all(rows[h] == r for h, r in initial.items()), "Original objects changed")
            for key, item in zip(handles, specs, strict=True):
                require(all(rows[key][k] == item[k] for k in ("type", "layer", "start", "end")), "Geometry mismatch")
            require(rows[handles[-1]]["measurement"] == 5000, "Dimension mismatch")

        _, ids = submit("create_entities_batch", {"entities": specs}, initial, created)
        baseline = read()
        patches = {ids[1]: {"end": [12000, 3600, 0]}, ids[2]: {"end": [12000, 3600, 0]},
                   "2A8": {"end": [2000, 800, 0], "color_index": 3}, "2B4": {"text": "普通图纸读写验证"}}

        def updated(rows, handles):
            require(set(handles) == set(patches) and set(rows) == set(baseline), "Changed scope")
            for key in rows:
                if key in patches:
                    require(all(rows[key][k] == v for k, v in patches[key].items()), f"Mismatch {key}")
                else:
                    require(rows[key] == baseline[key], f"Non-target changed {key}")

        edits = [{"handle": h, "etag": baseline[h]["etag"], "set": v} for h, v in patches.items()]
        ref, _ = submit("update_entities_batch", {"updates": edits}, baseline, updated)
        require(client.current(dwg)["undoableRequestId"] == ref, "Undo expired")
        undo = make_request("undo", target=target, referenceId=ref)
        record("undo_request", undo)
        reply = client.send(undo)
        record("undo", reply)
        require(reply["ok"] and reply["data"]["verified"] and not reply["saved"] and read() == baseline, "Undo mismatch")
        plot = client.call("preview", target=target, coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                           window=[6200, -1200, 12800, 3600])
        record("preview", plot)
        require(read() == baseline and sha256(dwg.read_bytes()).hexdigest().upper() == DIGEST, "File or model changed")
        record("pass", {"unchangedDisk": DIGEST, "final": baseline, "state": client.current(dwg)})
        print("PASS standalone", plot["path"], flush=True)


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--install", type=Path, required=True)
    ap.add_argument("--drawing", type=Path, required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    args = ap.parse_args()
    report = ROOT / "reports/runs" / f"ordinary-rw-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf-8") as out:
        run(args, out)
