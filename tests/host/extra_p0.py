"""M3 candidate P0 additions. Runs a single named scenario on a registered disposable fixture.
Adapted from tests/host/first_release.py for M3. Saving, deletion and shared edits are distinct modes.
No process launch, automatic retry, live user data or alternative CAD interface.
"""
import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys
from uuid import uuid4

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
HERE = ROOT / "tests/host"
TEMPLATE = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"
SCENARIOS = {
    "field": ("A", "P01 S07"), "pair": ("A", "T07"),
    "plain": ("C", "P01"), "drift": ("A", "P01 S07"),
    "large": ("B", "S06 E01"), "nodes": ("B", "P01 D03"),
    "mdi": ("A", "S01 S07 S08"), "standards": ("B", "S03 E02 Q01 O01"),
    "layers": ("B", "E02"), "bounds": ("B", "Q02"), "layout": ("C", "S02"),
    "grid": ("F", "S02 S05 S06 Q02"), "nested": ("E", "S05 B03"),
    "shared": ("E", "B03"), "isolate": ("E", "B03"), "attributes": ("E", "B01 B02"),
    "erase": ("A", "E03 S07"), "observe": ("A", "S07 E03"), "recover": ("A", "S07 S01"),
    "create": ("D", "P01"), "copy": ("D", "S08 P01"), "save": ("D", "S08 P01"),
    "reopen": ("G", "S08 P01"), "reread": ("D", "S08 P01"),
    "manual_select": ("A", "T07"), "manual_escape": ("A", "T07"), "vertices": ("A", "T07")
}


def digest(path):
    if path.resolve(strict=True) != path or path.stat().st_nlink != 1:
        raise ValueError("Redirected or hard-linked input")
    return hashlib.sha256(path.read_bytes()).hexdigest().upper()


def run(args, out):
    alias, workflows = SCENARIOS[args.case]
    base = ROOT / "sandbox/m2" / args.run
    start = json.loads((base / "start.json").read_text(encoding="utf8"))
    ready = json.loads((base / "lab/ready.json").read_text(encoding="utf8"))
    plugin = base / "lab/GcadAI.Plugin.dll"
    template = base / "A/同名测试.dwg"
    if not (sys.flags.isolated and sys.flags.no_site and sys.dont_write_bytecode
            and all(importlib.util.find_spec(k) is None for k in ("win32com","pythoncom","comtypes"))
            and base.resolve(strict=True) == base and start["run"] == args.run and start["controlled"] is True
            and start["pid"] == ready["pid"] == args.pid and start["start"] == str(ready["startTicks"])
            and Path(start["drawing"]) == template and digest(template) == TEMPLATE
            and Path(start["plugin"]) == plugin and digest(plugin) == start["sha"]
            and start["version"].startswith("0.3.0-m3.") and (not args.sha or start["sha"] == args.sha.upper())):
        raise ValueError("Wrong M3 host, candidate hash or isolated interpreter")
    if args.case in ("create", "copy", "save", "reopen", "reread", "observe"):
        key, permitted = ("erase", "A") if args.case == "observe" else ("export", "G")
        grant = base / f"lab/{key}.local"
        if grant.resolve(strict=True) != grant or grant.read_text("ascii") != f"{args.pid}:{start['start']}:{permitted}":
            raise ValueError("Missing Lab scope marker")
    runtime, = (base / "clients").glob("*/gcadai.exe")
    if runtime.resolve(strict=True) != runtime or runtime.stat().st_nlink != 1:
        raise ValueError("Redirected client")
    sdk = runtime.parent / "src/gcadai-python"
    sys.path[:0] = [str(sdk), str(HERE), str(ROOT / "examples/python")]
    from gcadai import Client, GcadError, make_request
    from gcadai.operations import Operations
    if args.case == "vertices":
        import gcad_engineering.geometry
        if not Path(gcad_engineering.geometry.__file__).resolve().is_relative_to(sdk):
            raise ValueError("Unexpected engineering SDK")
    from mdi import require
    from controlled import Controlled, ControlledBlocks
    from parameters import Case as FrameCase, Frame, model
    from privileged_cases import Trial, shared
    from standards import standards, layout
    for module in ("gcadai", "gcadai.client", "gcadai.transport", "gcadai.operations"):
        require(Path(sys.modules[module].__file__).resolve().is_relative_to(sdk), "Wrong Python SDK")

    class Site(Controlled):
        def __init__(self):
            self.run, self.pid, self.session, self.out = args.run, args.pid, args.session, out
            self.base = base
            self.cad = Client.connect(pid=self.pid, session_id=self.session, timeout=85)
            cap = self.cad.call("capabilities")
            self.log("capabilities", cap)
            require(cap["controlledWrite"] and not cap["testPaths"] and not cap["autoSave"]
                    and not cap["inspectionOnly"] and not cap["sandboxOnly"] and cap["protocol"] == 2
                    and {"save", "save_as", "erase_entities", "update_shared_definition"} <= set(cap["approvalMethods"])
                    and not set(cap["approvalMethods"]).intersection(cap["methods"])
                    and "erase_markers" not in cap["methods"] and "export_copy" not in cap["actions"]
                    and Path(cap["clientDirectory"]) == runtime.parent, "Wrong edition")
            docs = self.cad.call("documents")["documents"]
            require(all(d["named"] and d["path"] in {self.path(k) for k in "ABCDEFG"} for d in docs),
                    "Foreign drawing")
            self.lab("status")

        def lab(self, action, key=None):
            allowed = {("status", None)}
            if args.case == "drift":
                allowed.add(("framedrift", "A"))
            if args.case == "mdi":
                allowed |= {(name, k) for name in ("activate", "open", "close") for k in "ABC"}
                allowed.add(("openreadonly", "B"))
            if args.case in ("recover", "observe"):
                allowed |= {("open", "B"), ("activate", "A")}
                allowed |= {(v, "A") for v in ("externalstatus", "externaladd", "externaledit", "externalundo", "externalredo")}
                if args.case == "observe":
                    allowed |= {(v, "A") for v in ("externalerase", "externalrestore", "externalreerase")}
            if args.case == "copy":
                allowed.add(("register", "G"))
            if args.case == "save":
                allowed.add(("registersave", "D"))
            if args.case == "standards":
                allowed.add(("auditstandards", "B"))
            if args.case == "layout":
                allowed.add(("auditlayout", "C"))
            if args.case == "nested":
                allowed.add(("audit", "E"))
            require((action, key) in allowed, "Unexpected Lab request")
            return super().lab(action, key)

    site = Site()
    c, log = site.cad, site.log
    path = Path(site.path(alias))
    start_hash = digest(path)
    if alias in "BCEFG" or args.case == "reread":
        require(start_hash == Path(str(path) + ".sha256").read_text("ascii"), "Not the registered fixture")
    else:
        require(start_hash == TEMPLATE, "Unrecognized template")
    if args.case in ("mdi", "observe", "recover"):
        for k in ("BC" if args.case == "mdi" else "B"):
            fixture = Path(site.path(k))
            require(digest(fixture) == Path(str(fixture) + ".sha256").read_text("ascii"), "Missing registered marker")
    first = c.current(str(path))
    log("identity", dict(case=args.case, workflows=workflows.split(), binary=start["sha"],
                         version=start["version"], run=args.run, pid=args.pid, path=str(path), sha256=start_hash))
    log("initial", first)
    a = first["active"]
    target = a["target"]
    require(first["pluginVersion"] == start["version"] and not first["blocked"] and not first["pendingWriteId"]
            and not first["dispatchStalled"] and a["cmdActive"] == 0 and not a["isReadOnly"] and a["quiescent"]
            and a["editorQuiescent"] and not a["command"] and not a["cmdNames"], "Unverified target")
    if args.case != "layout":
        require(a["writeEnabled"] and target["space"] == "model" and
                a["unit"] == ("m" if alias == "F" else "mm"), "Wrong model, unit or write scope")
    if args.case in ("mdi", "erase", "observe", "recover"):
        require(len(first["documents"]) == 1 and not a["dbmod"], "Need sole clean A")

    def approval(method, plan):
        require(plan["approvalRequired"] and plan["preview"]["dry_run"] and len(plan["previewDigest"]) == 64,
                "No approval challenge")
        return dict(decision="approve_once", method=method, expectedPath=str(path),
                    validationId=plan["validationId"], previewDigest=plan["previewDigest"])

    def negative(op, method, params, plan):
        # Exercise the server with an independent transport, not just the SDK guard.
        fields = op._fields(method, params, write=True)
        grant = approval(method, plan)
        request = make_request("apply", validationId=plan["validationId"], **fields)
        site.reject(request, {"APPROVAL_REQUIRED"})
        for bad in (dict(grant, expectedPath=site.path("C")), dict(grant, previewDigest="0" * 64)):
            site.reject(make_request("apply", validationId=plan["validationId"], approval=bad, **fields),
                        {"APPROVAL_MISMATCH"})

    class FrameTrial(FrameCase):
        def __init__(self):
            self.cad, self.path, self.log, self.target = c, str(path), log, target

    def write_file(name, value):
        file = base / (name + "-" + uuid4().hex + ".json")
        with file.open("x", encoding="utf8") as output:
            json.dump(value, output, ensure_ascii=False)
        return str(file)

    def cli(action, *options, code="OK"):
        result = subprocess.run([str(runtime), action, "--pid", str(args.pid), "--session", args.session,
                                 "--path", str(path), *options], capture_output=True, timeout=75, encoding="utf8")
        reply = json.loads(result.stdout)
        log("native." + action, reply)
        require(reply.get("code") == code and (result.returncode == 0) == (code == "OK"),
                f"Unexpected client reply {reply.get('code')}: {reply.get('message')}. Stop; do not replay.")
        return reply

    def persist():
        require(digest(path) == TEMPLATE and path.parent.name == "D", "Source is not fresh D")
        original = FrameTrial().read(Operations(c, str(path)), Frame())
        before = first["active"]["dbmod"]
        require(before & 1, "No unsaved changes")
        copy = args.case == "copy"
        method = "save_as" if copy else "save"
        destination = Path(site.path("G")) if copy else path
        if copy:
            require(not destination.exists() and not Path(str(destination) + ".sha256").exists(), "Existing target")
            params = dict(confirm_all_changes=True, destination=str(destination))
        else:
            params = dict(confirm_all_changes=True, confirm_replace=True)
        op = Operations(c, str(path))
        if copy:
            try:
                op.validate(method, dict(params, destination=site.path("A")))
            except GcadError as exc:
                log("occupied", exc.response)
                require(exc.response["code"] == "OUTPUT_EXISTS", "Expected non-overwrite refusal")
            else:
                raise RuntimeError("Occupied output accepted")
        else:
            verified_g = Path(site.path("G"))
            require(digest(verified_g) == Path(str(verified_g) + ".sha256").read_text("ascii"),
                    "Verify the newly exported G before the in-place test")
            # Exercise a second-save condition without exposing any existing file:
            # seed a new .bak from this trial's newly verified G only.
            previous = path.with_suffix(".bak")
            with previous.open("xb") as f:
                f.write(Path(site.path("G")).read_bytes())
            previous_hash = digest(previous)
            try:
                op.validate(method, params)
            except GcadError as exc:
                log("backup_guard", exc.response)
                require(exc.response["code"] == "BACKUP_EXISTS", "Expected an explicit archive decision")
            else:
                raise RuntimeError("Existing backup was not protected")
            params["preserve_previous_bak"] = True
        unsigned = op.validate(method, params)
        negative(op, method, params, unsigned)
        # The native client persists the exact serialized plan and never grants consent itself.
        plan = cli("validate", "--method", method, "--input", write_file("args", params))["data"]
        preview = plan["preview"]
        require(preview["source"] == str(path) and preview["destination"] == str(destination)
                and preview["source_sha256"] == TEMPLATE and preview["source_dbmod"] == before
                and preview["affected_count"] == 4 and preview["groups"] == {"rack-01": original[0]["group_etag"]},
                "Incorrect file preflight")
        grant = approval(method, plan)
        options = ["--plan", plan["validationId"]]
        cli("apply", *options, code="APPROVAL_REQUIRED")
        require(digest(path) == TEMPLATE and FrameTrial().read(Operations(c, str(path)), Frame()) == original,
                "Unapproved change")
        reply = cli("apply", *options, "--approval", write_file("approval", grant))
        receipt = reply["data"]["receipt"]
        require(reply["committed"] and reply["saved"] and reply["data"]["verified"] and receipt["disk_verified"]
                and receipt["source_saved"] is not copy and receipt["sha256"] == digest(destination)
                and receipt["model_digest"] == preview["model_digest"] and receipt["groups"] == preview["groups"],
                "Missing verified disk copy")
        if copy:
            require(digest(path) == TEMPLATE and receipt["dbmod_after"] == before, "Source changed on copy")
        else:
            require(not (receipt["dbmod_after"] & 1) and digest(Path(receipt["backup"])) == TEMPLATE, "Backup mismatch")
            require(digest(Path(receipt["previous_bak_copy"])) == previous_hash, "Old BAK archive mismatch")
        with Path(str(destination) + ".sha256").open("x", encoding="ascii") as f:
            f.write(receipt["sha256"])
        native = site.lab("register" if copy else "registersave", "G" if copy else "D")
        require(native["sha256"] == receipt["sha256"] and
                FrameTrial().read(Operations(c, str(path)), Frame()) == original, "Independent readback failed")
        history = c.request_status(reply["requestId"])["result"]
        require(history["saved"] and history["data"]["receipt"] == receipt, "Lost saved status")
        log("verified_disk", native)

    class SharedTrial(Trial):
        def __init__(self):
            self.cad, self.log, self.path, self.target = c, log, path, target
            self.source = ControlledBlocks(site)

        def state(self, write=False):
            return self.source.state(write)

        def submit(self, ops, method, payload, count, review, check):
            require(method == "update_shared_definition" and path.parent.name == "E", "Unapproved block scope")
            original = self.state(True)["active"]
            plan = ops.validate(method, payload)
            log("shared_preview", plan)
            review(plan["preview"])
            require(plan["preview"]["affected_count"] == count, "Affected block count")
            negative(ops, method, payload, plan)
            require(self.state(True)["active"] == original, "Negative requests changed drawing")
            rid = uuid4().hex
            log("pending", dict(method=method, requestId=rid))
            result = ops.apply(plan["validationId"], request_id=rid, approval=approval(method, plan),
                               verify=lambda r: check(r["data"]["receipt"]))
            log("shared_commit", result)
            require(result["ok"] and result["data"]["verified"] and not result["saved"], "Shared commit failed")
            return rid

    def removal():
        require(digest(path) == TEMPLATE and path.parent.name == "A", "Not disposable A")
        layer = "M2_ERASE_TEST"

        def read():
            rows = model(Operations(c, str(path)))
            status = site.lab("status")["model"]
            log("rows", rows)
            require(status["path"] == str(path) and len(rows) == status["count"] and
                    [row["handle"] for row in rows] == [row["handle"] for row in status["entities"]],
                    "Independent model differs")
            return rows

        require(not read(), "Expect empty A")
        op = Operations(c, str(path))
        entities = [dict(type="Circle", layer=layer, center=[x, 100, 0], radius=25) for x in (100, 300)]
        entities.append(dict(type="Line", layer="0", start=[0, 0, 0], end=[400, 0, 0]))
        create = op.validate("create_entities_batch", dict(entities=entities, new_layers=[dict(name=layer, color_index=3)]))
        require(create["preview"]["affected_count"] == 3, "Unexpected marks")
        setup = op.apply(create["validationId"])
        log("setup", setup)
        require(setup["ok"], "Creation failed")
        initial = read()
        for row, expected in zip(initial, entities, strict=True):
            require(all(row[k] == v for k, v in expected.items()), "Unapproved mark")
        pin = lambda row: dict(handle=row["handle"], etag=row["etag"])
        method = "erase_entities"
        payload = dict(mode=method, confirm_count=1, targets=[pin(initial[0])],
                       updates=[dict(**pin(initial[1]), set={"color_index": 5})],
                       entities=[dict(type="Polyline", layer=layer, closed=True, elevation=0,
                                      vertices=[[260, 60], [340, 60], [340, 140], [260, 140]])])
        op = Operations(c, str(path))
        for invalid in (dict(payload, confirm_count=2), dict(payload, targets=[pin(initial[1])])):
            try:
                op.validate(method, invalid)
            except GcadError as exc:
                log("refused_plan", exc.response)
                require(exc.response["committed"] is False, "Invalid change")
            else:
                raise RuntimeError("Accepted conflicting targets")
        cursor = c.call("subscribe", target=target)["sequence"]
        plan = op.validate(method, payload)
        log("removal_preview", plan)
        p = plan["preview"]
        require(p["affected_count"] == 3 and p["confirm_count"] == 1 and p["targets"] == initial[:1]
                and p["model_count_after"] == 3, "Unexpected deletion scope")
        negative(op, method, payload, plan)
        require(read() == initial, "Preflight or refused apply changed model")
        ref = uuid4().hex
        log("pending", dict(method=method, requestId=ref))
        result = op.apply(plan["validationId"], request_id=ref, approval=approval(method, plan))
        log("removed", result)
        require(result["ok"] and result["data"]["verified"] and not result["saved"]
                and result["data"]["receipt"]["handles"] == [initial[0]["handle"]], "Unexpected receipt")
        after = read()
        require(len(after) == 3 and after[0]["handle"] == initial[1]["handle"] and after[0]["color_index"] == 5
                and after[1] == initial[2] and after[2]["type"] == "Polyline" and after[2]["closed"]
                and after[2]["area"] == 6400, "Unexpected companion changes")
        delta = c.call("changes", target=target, since=cursor)
        log("removal_delta", delta)
        require(not delta["requiresReread"] and len(delta["changes"]) == 1 and
                {i["handle"]: i["kind"] for i in delta["changes"][0]["objects"]} ==
                {initial[0]["handle"]: "deleted", initial[1]["handle"]: "modified",
                 after[2]["handle"]: "added"}, "Removal change set")
        result = c.call("undo", target=target, referenceId=ref)
        log("restored", result)
        require(result["verified"] and read() == initial, "One undo did not restore the model")

    def grid():
        from block_cases import Lab
        from grid_cases import inspect_grid

        class TrialGrid(Lab):
            def __init__(self):
                self.run, self.alias, self.cad, self.log = args.run, "F", c, log
                self.path, self.target = str(path), target
                self.allowed = {site.path(k) for k in "ABCDEFG"}
                self.ops = Operations(c, self.path)

        inspect_grid(TrialGrid(), "inspect")

    def missing_bounds():
        ops = Operations(c, str(path))
        payload = dict(include_extents=True, fields=["handle", "type", "bounds", "name", "text"])
        full = ops.read("query_entities", payload)["result"]
        log("all_bounds", full)
        found = {r["type"]: r for r in full["entities"]}
        require(full["count"] == 3 and full["unavailable_bounds"] == 2 and found["Text"]["bounds"] is None
                and found["BlockReference"]["bounds"] is None and found["BlockReference"]["name"] == "M2_EMPTY"
                and found["Line"]["bounds"] == [[2000, 0, 0], [2000, 500, 0]], "Bounds were lost or fabricated")
        area = ops.read("query_entities", dict(payload, bbox=[-100, -100, 2200, 900], bbox_mode="intersects"))["result"]
        log("bounded_window", area)
        require(area["unavailable_bounds"] == 2 and area["entities"] == [found["Line"]]
                and c.current(path)["active"] == a, "Bounds rejection changed sample")

    def human():
        require(len(first["documents"]) == 1 and target["space"] == "model", "Dedicated A required")
        pair = Operations(c, str(path)).read("query_entities")["result"]["entities"]
        require(len(pair) == 2 and [r.get("closed") for r in pair] == [False, True]
                and all(r["type"] == "Polyline" and r["layer"] == "0" for r in pair)
                and [r["vertices"] for r in pair] == [
                    [[100, 100, 0], [600, 100, 0], [850, 400, 0]],
                    [[1050, 200, 0], [1600, 200, 0], [1320, 550, 0]]], "Requires regression3.py pickfirst pair")
        if args.case == "vertices":
            from selected_vertices import run as number_selection
            number_selection(site, args.selection, Path(out.name))
            return
        from input_frame import InputFrame
        action = "selection" if args.case == "manual_select" else "cancel_selection"
        evidence = Path(out.name).parent / f"input-{args.run}-{action}-{uuid4().hex}.jsonl"

        class HumanInput(InputFrame):
            def __init__(self, sink):
                self.run, self.pid, self.session = args.run, args.pid, args.session
                self.cad, self.base, self.out = c, base, sink

        print("NATIVE INPUT", action, evidence, flush=True)
        with evidence.open("x", encoding="utf8") as output:
            HumanInput(output).execute(action)
        log("human_input", dict(action=action, file=evidence.name, sha256=digest(evidence), target=target))

    with c:
        if args.case == "large":
            from large_read import Large

            class ManyCircles(Large):
                def __init__(self):
                    self.cad, self.base, self.log, self.target = c, base, log, target

                def lab(self, action, alias=None):
                    return site.lab(action, alias)

                def state(self):
                    saved = c.current(str(path))
                    now = saved["active"]
                    require(now["target"] == target and now["cmdActive"] == 0 and now["writeEnabled"]
                            and not now["isReadOnly"] and now["unit"] == "mm" and not saved["blocked"]
                            and not saved["pendingWriteId"] and saved["pluginVersion"] == start["version"]
                            and {d["path"] for d in saved["documents"]} == {str(template), str(path)},
                            "Wrong large fixture")
                    return saved

            require(args.run.startswith("m3large"), "Require the large-fixture guard")
            ManyCircles().measure()
        elif args.case == "nodes":
            from rack_nodes import Rack, identify, BASE, WINDOW

            class Nodes(Rack):
                def __init__(self):
                    self.cad, self.base, self.log, self.target = c, base, log, target

            rack = Nodes()
            rack.execute("create", False)
            before = rack.snapshot()[1]
            identify(before, BASE)
            info = c.call("preview", target=target, window=WINDOW,
                          coordinates={"frame": "WCS", "unit": "mm", "angleUnit": "deg"})
            picture = Path(info["path"])
            require(picture.parent == runtime.parent / "sandbox/previews" and picture.stat().st_size == info["bytes"]
                    and picture.read_bytes().startswith(b"\x89PNG\r\n\x1a\n") and rack.snapshot()[1] == before,
                    "Node image or protected model changed")
            log("preview_png", dict(path=info["path"], sha256=digest(picture)))
            rack.execute("edit", False)
        elif args.case == "field":
            from input_frame import InputFrame
            require(len(first["documents"]) == 1 and site.lab("status")["model"]["count"] == 0, "Need blank A")

            class HumanFrame(InputFrame):
                def __init__(self):
                    self.run, self.pid, self.session = args.run, args.pid, args.session
                    self.cad, self.base, self.out, self.target = c, base, out, target

            user = HumanFrame()
            for kind, label, opts, code in (
                    ("two_points", "第1步 输入 100,100 回车", {"second_message":"第1步 第二点按一次 Esc"}, "CANCELLED"),
                    ("real", "第2步 输入 12000 回车", {"min":1, "max":10000}, "OUT_OF_RANGE"),
                    ("integer", "第3步 等两秒再输入 3 回车", {"timeout_ms":500}, "TIMEOUT")):
                answer = user.ask(kind, label, **opts)
                current = c.current(str(path))["active"]
                require(answer["code"] == code and current["cmdActive"] == 0 and current["dbmod"] == a["dbmod"]
                        and not model(Operations(c, str(path))) and site.lab("status")["model"]["count"] == 0,
                        "Cancel, rejection or timeout failed")
            user.execute("frame")
        elif args.case == "pair":
            require(len(first["documents"]) == 1 and site.lab("status")["model"]["count"] == 0, "Require blank A")
            site.begin()
            rows = [dict(type="Polyline", layer="0", closed=False, vertices=[[100,100,0],[600,100,0],[850,400,0]]),
                    dict(type="Polyline", layer="0", closed=True, vertices=[[1050,200,0],[1600,200,0],[1320,550,0]])]
            site.batch("create_entities_batch", {"entities": rows})
            require(site.lab("status")["model"]["count"] == 2, "Wrong pair")
        elif args.case == "plain":
            from plain_cases import PlainCase

            class Ordinary(PlainCase):
                def __init__(self):
                    self.cad, self.path, self.log, self.target = c, str(path), log, target
            Ordinary().execute("roundtrip", "left")
        elif args.case == "drift":
            from parametric_frame import update_group
            require(args.run.startswith("m3drift") and len(first["documents"]) == 1 and a["dbmod"] == 0,
                    "Use a fresh drift fixture")
            frame = FrameTrial()
            frame.run("create")
            op = Operations(c, str(path))
            before, original = frame.read(op, Frame())
            values = update_group(before, span=6000)
            plan = op.validate("update_group", values)
            log("frozen", plan)
            proof = site.lab("framedrift", "A")
            log("external", proof)
            live = model(Operations(c, str(path)))
            edits = [x for x, y in zip(live, original, strict=True) if x != y]
            require(len(edits) == 1 and edits[0]["handle"] == proof["handle"]
                    and edits[0]["end"] == [0, 2050, 0], "Independent column mismatch")
            frozen = make_request("apply", validationId=plan["validationId"],
                                  **op._fields("update_group", values, write=True))
            site.reject(frozen, {"STALE_PLAN", "STALE_READ", "GROUP_CHANGED"})
            for action in ("read", "validate"):
                try:
                    check = Operations(c, str(path))
                    if action == "read":
                        check.read("read_group", {"group_id": "rack-01"})
                    else:
                        check.validate("update_group", values)
                except GcadError as exc:
                    log("rejected_drift", exc.response)
                    require(exc.response["code"] == "GROUP_CHANGED" and not exc.response["committed"],
                            "Unexpected conflict")
                else:
                    raise RuntimeError("A stale group was accepted")
            require(model(Operations(c, str(path))) == live, "Unapproved repair or overwrite")
        elif args.case in ("create", "reopen", "reread"):
            if args.case == "reread":
                FrameTrial().read(Operations(c, str(path)), Frame())
            else:
                FrameTrial().run("create" if alias == "D" else "reopened")
        elif args.case in ("copy", "save"):
            persist()
        elif args.case == "standards":
            standards(site)
        elif args.case == "layers":
            site.layer_updates()
        elif args.case == "layout":
            layout(site)
        elif args.case == "bounds":
            missing_bounds()
        elif args.case == "grid":
            grid()
        elif args.case == "nested":
            site.blocks()
        elif args.case in ("manual_select", "manual_escape", "vertices"):
            human()
        elif args.case in ("observe", "recover"):
            from observer import exercise
            exercise(site, erase=args.case == "observe")
            if args.case == "recover":
                from extended_recovery import run as abandoned_response
                abandoned_response(site)
        elif args.case == "mdi":
            require(len(first["documents"]) == 1 and digest(path) == TEMPLATE, "Require sole test A")
            site.readonly()
            site.across()
            site.return_to_a()
            site.reopen()
            site.zero()
            site.command("activate", "B", "B")
            site.command("close", "B", "A")
            site.command("activate", "C", "C")
            site.command("close", "C", "A")
            site.expect("A", empty=True)
            op = Operations(c, str(path))
            unused = base / "试验旧计划.dwg"
            payload = dict(confirm_all_changes=True, destination=str(unused))
            plan = op.validate("save_as", payload)
            log("frozen_copy", plan)
            req = make_request("apply", validationId=plan["validationId"], approval=approval("save_as", plan),
                               **op._fields("save_as", payload, write=True))
            site.command("open", "B", "B")
            site.command("activate", "A", "A")
            back, _ = site.expect("A", empty=True)
            require(back["documentId"] == req["target"]["documentId"] and
                    back["activationId"] != req["target"]["activationId"], "Unchanged copy activation")
            site.reject(req, {"STALE_PLAN", "STALE_ACTIVATION"})
            require(not unused.exists(), "Revoked copy executed")
            site.command("activate", "B", "B")
            site.command("close", "B", "A")
            site.expect("A", empty=True)
        elif args.case == "erase":
            removal()
        elif args.case == "shared":
            shared(SharedTrial())
        elif args.case in ("isolate", "attributes"):
            from block_cases import run_blocks
            run_blocks(ControlledBlocks(site), args.case)
        final = c.current(str(path))
        log("final", final)
        require(not final["blocked"] and not final["pendingWriteId"] and not final["dispatchStalled"]
                and final["pluginVersion"] == start["version"] and final["active"]["cmdActive"] == 0,
                "Unresolved status or candidate changed")
        if args.case != "save":
            require(digest(path) == start_hash, "Unexpected disk change")
        else:
            require(digest(path) == Path(str(path) + ".sha256").read_text("ascii"), "D readback mismatch")
        require(digest(plugin) == start["sha"], "Candidate changed during case")
        log("pass", dict(case=args.case, workflows=workflows.split(), version=start["version"], sha=start["sha"]))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("--sha", help="Pin the expected candidate SHA-256 in addition to start.json")
    parser.add_argument("--selection", help="Original native selection log filename for vertices only")
    parser.add_argument("case", choices=tuple(SCENARIOS))
    args = parser.parse_args()
    if not re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", args.run):
        parser.error("Dedicated M3 run required")
    if args.sha and not re.fullmatch(r"[a-fA-F0-9]{64}", args.sha):
        parser.error("Expected a 64-character SHA-256")
    if (args.case == "vertices") != bool(args.selection):
        parser.error("--selection is mandatory for vertices and not accepted by other cases")
    report = ROOT / "reports/runs" / f"extra-p0-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(report, flush=True)
    with report.open("x", encoding="utf8") as stream:
        try:
            run(args, stream)
        except Exception as exc:
            print(json.dumps(dict(stage="failed", type=type(exc).__name__, message=str(exc)), ensure_ascii=False),
                  file=stream, flush=True)
            raise
    print("PASS", args.case)
