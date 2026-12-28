"""M3 integrated frame benchmark. Cold independent A per round. No save, close, erase or COM.

Use -I -S -B -X utf8. Round 0 is a disposable warmup, rounds 1..3 are measured.
After each round the operator reviews and discards the authorized Lab fixture separately.
"""

import argparse
from hashlib import sha256
import importlib.util
import json
from pathlib import Path
import re
from statistics import median
import struct
import sys
import time
from uuid import uuid4
import zlib

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
sys.path.insert(0, str(ROOT / "tests/performance"))
from bench_common import clock, digest, identity, PIN, require

RUNS = ROOT / "reports/runs"
WINDOW = [-500, -1100, 6500, 4150]


def signature(obj):
    return sha256(json.dumps(obj, sort_keys=True, separators=(",", ":"), allow_nan=False).encode()).hexdigest()


def png_check(info, client):
    path = Path(info["path"])
    require(path.resolve(strict=True).parent == client / "sandbox/previews" and info["window"] == WINDOW
            and path.suffix.lower() == ".png" and path.stat().st_size == info["bytes"], "Unexpected preview path or size")
    raw = path.read_bytes()
    require(raw.startswith(b"\x89PNG\r\n\x1a\n") and raw[12:16] == b"IHDR"
            and struct.unpack(">II", raw[16:24]) == (info["width"], info["height"]), "Wrong native PNG header")
    pos, data, layout = 8, bytearray(), bytearray()
    while pos < len(raw):
        length, kind = struct.unpack(">I4s", raw[pos:pos+8])
        payload = raw[pos+8:pos+8+length]
        checksum, = struct.unpack(">I", raw[pos+8+length:pos+12+length])
        require(zlib.crc32(kind + payload) == checksum, "Corrupt PNG chunk")
        if kind in (b"IHDR", b"PLTE", b"tRNS"):
            layout.extend(kind + payload)
        if kind == b"IDAT":
            data.extend(payload)
        pos += 12+length
    require(kind == b"IEND" and data, "Missing native PNG payload")
    return dict(**info, sha256=sha256(raw).hexdigest(), raster_stream=sha256(layout+zlib.decompress(data)).hexdigest())


def run(args, log):
    # The Lab reserves m3bench* for a different object whitelist which
    # excludes native dimensions. Use an ordinary m3frame* A fixture.
    require(not args.run.startswith("m3bench"), "Use m3frame... for a measured frame with dimensions")
    base = ROOT / "sandbox/m2" / args.run
    path = base / "A/同名测试.dwg"
    plugin = base / "lab/GcadAI.Plugin.dll"
    start = json.loads((base / "start.json").read_text("utf8"))
    ready = json.loads((base / "lab/ready.json").read_text("utf8"))
    ticks, image, _ = identity(args.pid)
    template = PIN["template"]["sha256"]
    require(base.resolve(strict=True) == base and start["controlled"] and start["run"] == args.run
            and start["pid"] == ready["pid"] == args.pid and str(ticks) == start["start"] == str(ready["startTicks"])
            and image.name.lower() == "gcad.exe" and digest(image) == PIN["sha256"]["gcad.exe"]
            and start["version"].startswith("0.3.0-m3.") and Path(start["plugin"]) == plugin
            and digest(plugin) == start["sha"] and Path(start["drawing"]) == path and digest(path) == template,
            "Not the registered, isolated M3 trial")
    executable, = (base / "clients").glob("*/gcadai.exe")
    require(executable.resolve(strict=True) == executable, "Redirected client")
    client = executable.parent
    sdk = client / "src/gcadai-python"
    sys.path[:0] = [str(sdk), str(ROOT / "tests/host"), str(ROOT / "examples/python")]
    from gcadai import Client
    from gcadai.operations import Operations
    from parameters import Frame, check_members, checked_frame, create_group, read_group, update_group, model
    for module in ("gcadai", "gcadai.operations", "gcadai.client", "gcadai.transport"):
        require(Path(sys.modules[module].__file__).resolve().is_relative_to(sdk), "Use only the extracted SDK")
    sdk_hash = signature({f.name: digest(f) for f in (sdk / "gcadai").glob("*.py")})
    log("binding", dict(run=args.run, pid=args.pid, round=args.round, ticks=ticks, path=str(path), client=str(client),
                        template=template, sdk=sdk_hash, binary=start["sha"], version=start["version"],
                        driver=digest(Path(__file__).resolve()), frame=digest(ROOT / "examples/python/parametric_frame.py"),
                        checks=digest(ROOT / "tests/host/parameters.py")))
    with Client.connect(pid=args.pid, session_id=args.session, timeout=120) as cad:
        cap = cad.call("capabilities")
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["sandboxOnly"] and not cap["autoSave"]
                and not cap["testPaths"] and set(["create_group", "update_group", "read_group"]) <= set(cap["methods"])
                and "preview" in cap["actions"] and Path(cap["clientDirectory"]) == client, "Wrong endpoint")
        target = cad.current(path)["active"]["target"]

        def state():
            status = cad.current(path)
            a = status["active"]
            require(a["target"] == target and target["space"] == "model" and a["insunits"] == 4 and a["unit"] == "mm"
                    and a["documentCount"] == len(status["documents"]) == 1 and a["cmdActive"] == 0 and a["writeEnabled"]
                    and a["undoRecording"] and not a["isReadOnly"] and not status["pendingWriteId"] and not status["blocked"]
                    and status["pluginVersion"] == start["version"] and not status["dispatchStalled"], "Lost Lab A")
            return a

        initial = state()
        require(initial["dbmod"] in (0, 4, 16, 20) and not model(Operations(cad, path)), "Need an empty A")
        log("initial", initial)
        wire = []
        exchange = cad._pipe.exchange
        def meter(data, timeout):
            begin = clock()
            raw = exchange(data, timeout)
            elapsed = clock()-begin
            request = json.loads(data)
            wire.append(dict(id=request["requestId"], action=request["action"], method=request.get("method"),
                             seconds=elapsed, sent=len(data), received=len(raw)))
            return raw
        cad._pipe.exchange = meter
        first, final = Frame(), Frame(span=6000, right_height=3600)
        times, details = {}, {}

        def verify_model(ops, frame):
            group = read_group(ops)
            rows = model(ops)
            require(checked_frame(group) == frame, "Wrong frame parameters")
            check_members(rows, group["members"], frame)
            dim, = [r for r in rows if r["type"] == "AlignedDimension"]
            require(dim.get("text") in (None, "", "<>") and dim["dim_lfac"] == 1 and dim["dim_style"] == "ISO-25"
                    and abs(dim["dim_scale"]-scale) <= 1e-7 and abs(dim["measurement"]-frame.span) <= 1e-7,
                    "Unexpected measurement, scale or literal dimension override")
            return group, rows

        def submit(ops, method, payload, goal, previous=None):
            prefix = "create" if previous is None else "update"
            old = state()
            t0 = clock()
            plan = ops.validate(method, payload)
            times[prefix+"_validate_s"] = clock()-t0
            preview = plan["preview"]
            require(preview["dry_run"] and not preview["committed"] and preview["affected_count"] == 4
                    and preview["parameters"] == goal.parameters() and plan["revision"] == old["revision"],
                    "Wrong preflight")
            check_members([], preview["members"], goal, preview=True)
            if previous is None:
                require(not model(ops), "Creation preview wrote to A")
            else:
                require(preview["group_etag"] == previous[0]["group_etag"]
                        and verify_model(ops, first) == previous, "Update preview changed A")
            now = state()
            require((old["dbmod"], old["revision"]) == (now["dbmod"], now["revision"]), "Preflight drift")
            ref = uuid4().hex
            log("pending", dict(method=method, requestId=ref, validation=plan["validationId"]))
            verified = []
            def verify(reply):
                read_start = clock()
                receipt = reply["data"]["receipt"]
                require(reply["committed"] and reply["data"]["verified"] and reply["data"]["changed"]
                        and not reply["saved"] and receipt["plan_id"] == plan["validationId"], "Commit incomplete")
                group, rows = verify_model(Operations(cad, path), goal)
                require(receipt["group_etag"] == group["group_etag"] and receipt["members"] == group["members"]
                        and group["version"] == (2 if previous else 1), "Receipt mismatch")
                if previous:
                    def roles(g):
                        return {r["id"]:r["handle"] for r in g["members"]}
                    require(roles(previous[0]) == roles(group), "Changed frame identities")
                verified.append((group, rows))
                times[prefix+"_read_s"] = clock()-read_start
            t1 = clock()
            result = ops.apply(plan["validationId"], request_id=ref, verify=verify)
            require(result["ok"] and len(verified) == 1, "Check request " + ref + ", do not replay")
            times[prefix+"_apply_s"] = clock()-t1-times[prefix+"_read_s"]
            details[prefix] = dict(request=payload, preview=preview, receipt=result["data"]["receipt"], rows=verified[0][1])
            return verified[0]

        started = clock()
        ops = Operations(cad, path)
        catalog = ops.read("catalog")["result"]
        style, = [r for r in catalog["dimension_details"] if r["current"]]
        require(style["name"] == "ISO-25" and style["linear_factor"] == 1 and style["text_height"] > 0,
                "Unexpected current dimension style")
        scale = 125 / style["text_height"]
        original = submit(ops, "create_group", create_group(first, style=style["name"], dim_scale=scale), first)
        changed = submit(Operations(cad, path), "update_group", update_group(original[0], span=6000, right_height=3600),
                         final, original)
        out_start = clock()
        info = cad.call("preview", target=target, window=WINDOW, coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"))
        png = png_check(info, client)
        end = clock()
        timed = wire.copy()
        times.update(elapsed_s=end-started, export_s=end-out_start, read_s=times["create_read_s"]+times["update_read_s"])
        # The preview command may invalidate undo eligibility and increase
        # revision. Never use a stale binding to inspect the post-plot state.
        post = verify_model(Operations(cad, path), final)
        after = state()
        require(post == changed and after["dbmod"] & 1 and digest(path) == template, "PNG changed the model or disk")
        require(all(initial[k] == after[k] for k in ("target", "layout", "unit", "ucs", "backgroundPlot")),
                "Drawing environment changed")
        end_ticks, _, peak = identity(args.pid)
        require(end_ticks == ticks, "Host changed")
        host = {}
        for file in (client / "logs").glob(f"{args.pid}-*.jsonl"):
            for row in file.read_text(encoding="utf-8-sig").splitlines():
                record = json.loads(row)
                if record.get("kind") == "response":
                    entry = record["detail"]
                    host[entry["requestId"]] = entry["elapsedMs"]
        for item in timed:
            item["host_ms"] = host.get(item["id"])
        log("model", details)
        log("png", png)
        log("wire", timed)
        log("final", after)
        def normalized(snapshot):
            group, rows = snapshot
            table = {r["handle"]:r for r in rows}
            fields = ("type", "layer", "start", "end", "length", "measurement", "color_index", "linetype",
                      "lineweight", "dim_style", "dim_scale", "dim_lfac", "text")
            return dict(parameters=group["parameters"], relations=group["relations"],
                        members={m["id"]:{k:table[m["handle"]][k] for k in fields if k in table[m["handle"]]}
                                 for m in group["members"]})
        log("pass", dict(index=args.round, **times, handles=sorted(r["handle"] for r in post[1]),
                         geometry=signature([normalized(original), normalized(changed)]), peak_host_bytes=peak,
                         wire_calls=len(timed), sent=sum(x["sent"] for x in timed), received=sum(x["received"] for x in timed),
                         host_ms=sum(x["host_ms"] for x in timed) if all(x["host_ms"] is not None for x in timed) else None,
                         regen_s=None, manual_interventions=0, saved=False, reset="separate_review_required"))


def discarded(binding, result):
    base = ROOT / "sandbox/m2" / binding["run"]
    require(base / "A/同名测试.dwg" == Path(binding["path"]) and digest(Path(binding["path"])) == binding["template"],
            "Changed DWG")
    reviews = {}
    for file in sorted((p for p in (base / "lab").glob("*.json") if p.stem.isdecimal()), key=lambda p:int(p.stem)):
        item = json.loads(file.read_text("utf8"))
        row = item.get("result")
        if not item.get("ok") or not isinstance(row, dict) or row.get("target") != "A":
            continue
        current = row.get("state", {})
        if current.get("path") == binding["path"] and current.get("count") == 4:
            if sorted(e["handle"] for e in current.get("entities", [])) == result["handles"]:
                reviews[row["digest"]] = file.name
        if row.get("closed") and row.get("path") == binding["path"] and row.get("digest") in reviews:
            return dict(review=reviews[row["digest"]], discard=file.name, digest=row["digest"])
    return None


def summarize(paths):
    records, keys, previews, resets = [], [], [], []
    starts = []
    for i, path in enumerate(paths):
        require(path.resolve(strict=True).parent == RUNS and path.is_file(), "Use reports/runs JSONL files")
        events = [json.loads(s) for s in path.read_text("utf8").splitlines()]
        require(events[-1]["stage"] == "pass" and not any(e["stage"] == "failed" for e in events), "Incomplete round")
        row = events[-1]["data"]
        binding, = [e["data"] for e in events if e["stage"] == "binding"]
        png, = [e["data"] for e in events if e["stage"] == "png"]
        require(binding["round"] == row["index"] == i and not row["saved"], "Use warmup then formal 1..3")
        require(png_check({k:png[k] for k in ("path", "width", "height", "bytes", "window", "device")},
                          Path(binding["client"])) == png, "PNG no longer matches the evidence")
        keys.append((*(binding[k] for k in ("template", "binary", "driver", "sdk", "frame", "checks")),
                     row["geometry"], png["device"], png["width"], png["height"], tuple(png["window"])))
        starts.append(binding["ticks"])
        previews.append(png["raster_stream"])
        resets.append(discarded(binding, row))
        records.append(row)
    require(len(set(keys)) == 1 and len(set(starts)) == 4 and starts == sorted(starts), "Mismatched fixtures or tools")
    metrics = {}
    for key in records[0]:
        if key.endswith("_s") or key in ("sent", "received", "host_ms", "wire_calls", "manual_interventions", "peak_host_bytes"):
            vals = [r[key] for r in records[1:]]
            metrics[key] = None if None in vals else dict(median=median(vals), maximum=max(vals))
    return dict(warmup=paths[0].name, rounds=[p.name for p in paths[1:]], successes=3, failures=0, metrics=metrics,
                raster_stream_equal=len(set(previews)) == 1, restoration=resets, reset_verified=all(resets),
                timing="Separate fresh processes, measured from SDK operation binding through verified PNG bytes. Post-plot recheck and discard excluded.",
                caveat="Not a same-process warm benchmark. Review each native image. Peak memory is the host lifetime maximum.",
                comparison="No equivalent persistent parameter-group and native-preview implementation established for COM or AutoLISP.")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run")
    parser.add_argument("--pid", type=int)
    parser.add_argument("--session")
    parser.add_argument("--round", type=int, choices=range(4))
    parser.add_argument("--summary", nargs=4, type=Path)
    args = parser.parse_args()
    if args.summary:
        result = summarize(args.summary)
        output = RUNS / f"bench-frame-summary-{uuid4().hex}.json"
        with output.open("x", encoding="utf8") as stream:
            json.dump(result, stream, ensure_ascii=False, allow_nan=False, indent=2)
        print(output)
        print(json.dumps(result, ensure_ascii=False))
    else:
        require(sys.flags.isolated and sys.flags.no_site and sys.flags.dont_write_bytecode and sys.maxsize > 2**32
                and all(importlib.util.find_spec(name) is None for name in ("pythoncom", "win32com", "comtypes")),
                "Use x64 -I -S -B")
        require(re.fullmatch("m3[A-Za-z0-9_-]{1,46}", args.run or "") and args.pid and 0 < args.pid < 2**31
                and re.fullmatch("[0-9a-fA-F]{32}", args.session or "") and args.round is not None, "Missing Lab identity")
        output = RUNS / f"bench-frame-{args.run}-r{args.round}-{uuid4().hex}.jsonl"
        print(output, flush=True)
        with output.open("x", encoding="utf8") as stream:
            def record(stage, data):
                print(json.dumps(dict(stage=stage, data=data, utc=time.time()), ensure_ascii=False, allow_nan=False),
                      file=stream, flush=True)
            try:
                run(args, record)
            except Exception as error:
                record("failed", dict(message=str(error), request=getattr(error, "request_id", None)))
                raise
        print("PASS", args.round)
