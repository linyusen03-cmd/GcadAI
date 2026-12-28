"""Controlled .NET worker. Use x64 Python -I -S -B. Never imports a fallback."""

import importlib.util
import json
from pathlib import Path
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_common import ROOT, WINDOW, Trial, clock, expected, fingerprint, grid, grid_point, options, require, specs, values

require(sys.flags.no_site and importlib.util.find_spec("win32com") is None, "Use isolated -I -S -B")
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai import Client
from gcad_engineering.session import Drawing


class Net:
    def __init__(self, trial, cad):
        self.t, self.cad = trial, cad
        self.args, self.log = trial.args, trial.log
        cap = cad.call("capabilities")
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["autoSave"] and not cap["sandboxOnly"]
                and not cap["testPaths"] and Path(cap["clientDirectory"]) == trial.client, "Wrong endpoint")
        self.log("capabilities", cap)
        from bench_common import digest
        packaged = trial.client / "src/gcadai-python"
        for module in ("gcadai", "gcad_engineering"):
            active = Path(sys.modules[module].__file__).resolve().parent
            files = {p.name: digest(p) for p in active.glob("*.py")}
            require(files == {p.name: digest(p) for p in (packaged / module).glob("*.py")}, "SDK drift")
            self.log("verified_sdk", dict(module=module, files=files, isolated=sys.flags.no_site))
        self.target = cad.current(trial.path)["active"]["target"]
        self.state()
        self.d = Drawing(cad, trial.path)
        self.exchanges = []
        exchange = cad._pipe.exchange

        def measure(data, timeout):
            start = clock()
            raw = exchange(data, timeout)
            seconds = clock() - start
            req = json.loads(data)
            self.exchanges.append(dict(id=req["requestId"], action=req["action"], sent=len(data), received=len(raw), seconds=seconds))
            return raw
        cad._pipe.exchange = measure

    def state(self):
        state = self.cad.current(self.t.path)
        a = state["active"]
        expected = {"A": (4, "mm"), "F": (6, "m")}[self.args.alias]
        allowed = {str(self.t.path), str(self.t.base / "A/同名测试.dwg")}
        require(a["target"] == self.target and self.target["space"] == "model" and a["cmdActive"] == 0
                and (a["insunits"], a["unit"]) == expected and a["writeEnabled"] and not a["isReadOnly"]
                and not state["blocked"] and not state["pendingWriteId"] and state["pluginVersion"] == self.t.start["version"]
                and {d["path"] for d in state["documents"]} <= allowed, "Lost target")
        return a

    def rows(self, mode):
        params = dict(fields=["start", "end", "layer"])
        if mode == "window":
            params.update(bbox=WINDOW, bbox_mode="within")
        if mode == "lines":
            params["fields"].extend(["text", "text_style", "position", "height", "color_index",
                                     "linetype", "linetype_scale", "lineweight"])
        return {r["handle"]: values(r, mode == "lines") for r in self.d.entities(page_size=5000, **params)}

    def write(self, method, payload, n):
        started = clock()
        preview = self.d.validate(method, payload)
        validated = clock()
        require(preview["preview"]["dry_run"] and not preview["preview"]["committed"]
                and preview["preview"]["affected_count"] == n, "Invalid preflight")
        rid = uuid4().hex
        self.log("pending", dict(id=rid, method=method, count=n))
        reply = self.d.apply(preview["validationId"], request_id=rid)
        committed = clock()
        require(reply["ok"] and reply["committed"] and reply["data"]["verified"] and not reply["saved"],
                f"Stop at {rid}. Do not replay")
        self.d = self.d.refreshed()
        return rid, reply["data"]["receipt"], dict(validate_s=validated-started, apply_s=committed-validated)

    def confirm_view(self):
        # Explicit, read-only rebinding after a stale cursor. Original evidence
        # is immutable and every handle and endpoint must be identical.
        from bench_common import digest
        prior = self.t.load()
        snapshot = self.state()
        require(self.args.alias == "A" and (snapshot["dbmod"] ^ prior["dbmod"]) in (4, 16, 20)
                and not self.t.confirmation.exists(), "Not eligible for read-only reconfirmation")
        rows = {k: fingerprint(self.rows(k), list(grid(self.args.size, "A", k)), handles=True)
                for k in ("full", "window")}
        require(all(prior[k] == v for k, v in rows.items()) and snapshot == self.state(), "Changed grid")
        self.t.verify()
        confirmed = dict(**rows, prior_sha=digest(self.t.ticket), binding=self.t.binding, dbmod=snapshot["dbmod"],
                         revision=snapshot["revision"], target=snapshot["target"])
        with self.t.confirmation.open("x", encoding="utf8") as f:
            json.dump(confirmed, f, allow_nan=False)
        self.log("confirmed", confirmed)

    def prepare(self):
        t, n = self.t, self.args.size
        mark = self.state()["dbmod"]
        require(not t.ticket.exists() and (mark == 0 or (self.args.alias == "A" and mark in (4, 16, 20))),
                "Require the unchanged drawing database of a dedicated fixture")
        self.log("initial_dbmod", mark)
        if self.args.alias == "A":
            require(self.d.result("query_entities", count_only=True)["count"] == 0, "A is not empty")
        if self.args.case == "setup-lines":
            require(not self.d.result("get_layers", names=[t.layer])["layers"], "Existing layer")
            self.write("create_layers_batch", dict(new_layers=[dict(name=t.layer, color_index=4)]), 1)
            layer, = self.d.result("get_layers", names=[t.layer])["layers"]
            require(layer["name"] == t.layer and layer["color_index"] == 4 and not layer["locked"]
                    and not self.rows("lines"), "Invalid benchmark layer")
            t.issue(dict(layer=layer, dbmod=self.state()["dbmod"]))
            return
        created = []
        if self.args.alias == "A":
            for start in range(0, n, 50000):
                points = (grid_point(i, "A") for i in range(start, min(start+50000, n)))
                entities = [dict(type="Line", layer="0", start=a, end=b) for a, b in points]
                _, receipt, elapsed = self.write("create_entities_batch", dict(entities=entities), len(entities))
                created.extend(receipt["handles"])
                self.log("setup_batch", elapsed)
        rows = self.rows("full")
        require(not created or set(created) == set(rows), "Different setup handles")
        region = self.rows("window")
        require(all(rows[h] == r for h, r in region.items()), "Window objects differ from baseline")
        evidence = {mode: fingerprint(items, list(grid(n, self.args.alias, mode)), handles=True)
                    for mode, items in (("full", rows), ("window", region))}
        evidence.update(sample=list(rows)[0], dbmod=self.state()["dbmod"])
        t.issue(evidence)

    def host_ms(self, calls):
        timings = {}
        for file in (self.t.client / "logs").glob(f"{self.args.pid}-*.jsonl"):
            for line in file.read_text(encoding="utf-8-sig").splitlines():
                item = json.loads(line)
                if item["kind"] == "response":
                    d = item["detail"]
                    timings[d["requestId"]] = d["elapsedMs"]
        ids = [e["id"] for e in calls]
        return sum(timings[k] for k in ids) if set(ids) <= timings.keys() else None

    def measure(self):
        t, n = self.t, self.args.size
        fresh = self.args.case == "fresh-lines"
        baseline = None if fresh else t.load()
        writing = self.args.case in ("lines", "fresh-lines")
        targets = ({"lines": expected(n, t.layer)} if writing else
                   {m: list(grid(n, self.args.alias, m)) for m in ("full", "window")})
        payload = dict(entities=list(specs(n, t.layer))) if writing else None
        if fresh:
            require(self.args.alias == "A" and not self.rows("lines") and
                    not self.d.result("get_layers", names=[t.layer])["layers"], "Expected blank A without the layer")
            payload["new_layers"] = [dict(name=t.layer, color_index=4)]
            self.log("fresh_baseline", dict(dbmod=self.state()["dbmod"], count=0, layer=t.layer))
        elif writing:
            require(self.d.result("get_layers", names=[t.layer])["layers"] == [baseline["layer"]]
                    and not self.rows("lines"), "Incorrect source model")

        def run(mode):
            dbmod = self.state()["dbmod"]
            if not writing:
                require(dbmod == baseline["dbmod"], "Modified fixture")
            self.exchanges.clear()
            start = clock()
            timings = {}
            if writing:
                rid, receipt, timings = self.write("create_entities_batch", payload, 2*n)
            before_read = clock()
            rows = self.rows(mode)
            after_read = clock()
            calls = self.exchanges.copy()
            fp = fingerprint(rows, targets[mode], handles=not writing)
            if writing:
                require(set(receipt["handles"]) == set(rows), "Unexpected created handles")
                u = clock()
                result = self.cad.call("undo", target=self.target, referenceId=rid)
                elapsed = clock() - u
                self.d = self.d.refreshed()
                require(result["verified"] and result["undone"] and not self.rows("lines"), "Undo failed")
                if fresh:
                    require(not self.d.result("get_layers", names=[t.layer])["layers"], "New layer survived undo")
                timings.update(undo_s=elapsed, undo_verified=True)
            else:
                require(fp == baseline[mode] and self.state()["dbmod"] == dbmod, "Read differs")
            self.state()
            return dict(**fp, **timings, elapsed_s=after_read-start, read_s=after_read-before_read,
                        host_ms=self.host_ms(calls),
                        regen_s=None, export_s=None, wire_calls=len(calls), exchanges=calls,
                        sent=sum(x["sent"] for x in calls), received=sum(x["received"] for x in calls))
        t.measure(run)


if __name__ == "__main__":
    args = options("net")
    trial = Trial("net", args)
    with Client.connect(pid=args.pid, session_id=args.session, timeout=180) as client:
        worker = Net(trial, client)
        if args.case == "confirm-view":
            worker.confirm_view()
        elif args.case in ("prepare", "setup-lines"):
            worker.prepare()
        else:
            worker.measure()
