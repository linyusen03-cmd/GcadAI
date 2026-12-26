"""M2 performance harness. Sequential sessions, one E fixture, complete readback before each U."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import statistics
import sys
import time
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import Case, ROOT, make_request, require
from gcadai.operations import Operations


def digest(data):
    return sha256(json.dumps(data, sort_keys=True, separators=(",", ":"), ensure_ascii=False).encode()).hexdigest()


def block(i):
    return dict(type="BlockReference", name="M24_TAGGED", layer="0", position=[5000 + 100*(i % 100), 30*(i//100), 0],
                rotation=0, scale=[1, 1, 1], attributes={"ID": f"ID-{1001+i:04d}", "KEEP": f"KEEP-{1001+i:04d}"})


def specs(mode, n):
    if mode == "insert":
        return [block(i) for i in range(n)]
    entities = []
    for i in range(n):
        x, y = 100*(i % 100), 3000 + 50*(i//100)
        entities.extend([dict(type="Line", layer="0", start=[x, y, 0], end=[x+60, y, 0]),
                         dict(type="Text", layer="0", text=f"T{i:05d}", text_style="Standard",
                              position=[x, y+5, 0], height=5)])
    return entities


def attrs(row):
    return {r["tag"]: r["text"] for r in row["attributes"]}


def check_created(spec, actual):
    for key, value in spec.items():
        result = attrs(actual) if key == "attributes" else actual[key]
        require(result == value, f"Wrong {key} on {actual['handle']}")
    if "attributes" in spec:
        for obj, dy in zip(actual["attributes"], (2, 8), strict=True):
            x, y, _ = actual["position"]
            require(obj["position"] == [x, y+dy, 0] and obj["height"] == 3, "Attribute insertion geometry")


class Benchmark(Case):
    def start(self, mode, n):
        require(mode == "lines" or (mode in ("insert", "attributes", "move") and n == 1000),
                "Large block batches disabled after the ext08 native undo incident")
        self.mode, self.n, self.path_e = mode, n, self.path("E")
        self.cad.timeout = 120
        s = self.cad.current(self.path_e)
        self.target = s["active"]["target"]
        self.state()
        self.exchanges = []
        exchange = self.cad._pipe.exchange

        def measured(data, timeout):
            begin = time.perf_counter()
            reply = exchange(data, timeout)
            elapsed = time.perf_counter() - begin
            request = json.loads(data)
            self.exchanges.append(dict(id=request["requestId"], action=request["action"], sent=len(data),
                                       received=len(reply), seconds=elapsed))
            return reply

        self.cad._pipe.exchange = measured
        self.original = self.read()
        self.fingerprint = digest(self.original)
        self.targets = [r for r in self.original.values() if r.get("name") == "M24_TAGGED"]
        baseline = 1000
        require(len(self.original) == baseline + 2 and len(self.targets) == baseline and
                sum(1 for r in self.original.values() if r.get("name") == "M24_OUTER") == 2,
                "Unexpected starting count")
        for i, row in enumerate(self.targets, 1):
            require(row["type"] == "BlockReference" and row["layer"] == "0" and
                    attrs(row) == {"ID": f"ID-{i:04d}", "KEEP": f"KEEP-{i:04d}"}, "Unrecognized E contents")
            require(row["position"] == [100*((i-1) % 40), 30*((i-1)//40), 0], "Unexpected source grid")
        audit = self.lab("status")["model"]
        require(audit["count"] == 1002 and audit["attributeCount"] == 1000, "Independent source")
        self.log("setup", dict(target=self.target, mode=mode, n=n, baseline=baseline, digest=self.fingerprint))
        if mode in ("lines", "insert"):
            self.method = "create_entities_batch"
            self.payload = {"entities": specs(mode, n)}
        else:
            self.method = "update_entities_batch"
            updates = []
            for i, row in enumerate(self.targets):
                patch = {"attributes": {"ID": f"REV-{i+1:05d}"}} if mode == "attributes" else {"delta": [7, 11, 0]}
                updates.append(dict(handle=row["handle"], etag=row["etag"], set=patch))
            self.payload = {"updates": updates}
        self.count = len(next(iter(self.payload.values())))

    def state(self):
        s = self.cad.current(self.path_e)
        a = s["active"]
        require(a["target"] == self.target and a["writeEnabled"] and not a["isReadOnly"] and a["unit"] == "mm"
                and a["cmdActive"] == 0 and not s["pendingWriteId"] and not s["blocked"], "Not writable E")
        return s

    def read(self):
        ops = Operations(self.cad, self.path_e)
        rows = {}
        offset = 0
        while True:
            result = ops.read("query_entities", dict(offset=offset, limit=1000))["result"]
            for row in result["entities"]:
                require(row["handle"] not in rows, "Repeated handle")
                rows[row["handle"]] = row
            offset = result["next_offset"]
            if offset is None:
                break
            require(offset == len(rows), "Gap in paging")
        require(len(rows) == result["count"] == result["scanned"], "Incomplete readback")
        return rows

    def verify(self, reply):
        require(reply["ok"] and reply["committed"] and not reply["saved"] and reply["data"]["verified"],
                "Check original receipt")
        actual = self.read()
        receipt = reply["data"]["receipt"]
        handles = receipt["handles"]
        require(receipt["affected_count"] == self.count == len(handles) == len(set(handles)), "Wrong count")
        if "entities" in self.payload:
            require(len(actual) == len(self.original)+self.count and set(handles).isdisjoint(self.original), "Created set")
            for h, spec in zip(handles, self.payload["entities"], strict=True):
                check_created(spec, actual[h])
        else:
            require(set(actual) == set(self.original) and handles == [r["handle"] for r in self.targets],
                    "Updated handle mismatch")
            for i, h in enumerate(handles):
                old, row = self.original[h], actual[h]
                require(row["etag"] != old["etag"] and old["definition"] == row["definition"] and
                        old["rotation"] == row["rotation"] and old["scale"] == row["scale"] and
                        old["layer"] == row["layer"], "Changed symbol, transform or layer")
                if self.mode == "attributes":
                    require(row["position"] == old["position"] and attrs(row) == {**attrs(old), "ID": f"REV-{i+1:05d}"},
                            "Attribute edit")
                else:
                    x, y, z = old["position"]
                    require(row["position"] == [x+7, y+11, z] and attrs(old) == attrs(row), "Block position")
                for a, b in zip(row["attributes"], old["attributes"], strict=True):
                    point = b["position"].copy()
                    if self.mode == "move":
                        point[0] += 7
                        point[1] += 11
                    expected = {**b, "position": point}
                    if self.mode == "attributes" and b["tag"] == "ID":
                        expected["text"] = f"REV-{i+1:05d}"
                    require(a == expected, "Attribute geometry or non-target field changed")
        affected = set(handles)
        require(all(actual[h] == row for h, row in self.original.items() if h not in affected), "Other object changed")
        return digest(actual)

    def trial(self, index):
        state = self.state()
        ops = Operations(self.cad, self.path_e)
        self.exchanges.clear()
        ref = uuid4().hex
        times = {}
        start = time.perf_counter()
        plan = ops.validate(self.method, self.payload)
        times["validate"] = time.perf_counter() - start
        require(plan["preview"]["affected_count"] == self.count and self.state()["active"] == state["active"],
                "Preflight changed document or count")
        self.log("pending", dict(index=index, ref=ref, target=self.target, method=self.method,
                                 plan=plan["validationId"], payloadSha=digest(self.payload)))
        start = time.perf_counter()
        proof = {}

        def check(reply):
            times["apply_to_readback"] = time.perf_counter() - start
            now = time.perf_counter()
            proof["after"] = self.verify(reply)
            times["verify"] = time.perf_counter() - now

        reply = ops.apply(plan["validationId"], request_id=ref, verify=check)
        require(reply["ok"] and proof and self.state()["undoableRequestId"] == ref, f"Inspect {ref}")
        undo = make_request("undo", referenceId=ref, target=self.target)
        self.log("pending_undo", undo)
        start = time.perf_counter()
        answer = self.cad.send(undo)
        times["undo"] = time.perf_counter() - start
        require(answer["ok"] and answer["data"]["verified"], "Undo outcome not confirmed")
        now = time.perf_counter()
        proof["restored"] = digest(self.read())
        times["restore_read"] = time.perf_counter() - now
        require(proof["restored"] == self.fingerprint, "Restored model differs")
        audit = {k: sum(v[k] for v in self.exchanges) for k in ("sent", "received")}
        audit["calls"] = len(self.exchanges)
        self.log("round", dict(index=index, proof=proof, elapsed_s=times, wire=audit, calls=self.exchanges))
        print(index, "applied", round(times["apply_to_readback"], 3), "verified", round(times["verify"], 3),
              "undo", round(times.get("undo", 0), 3), flush=True)
        return dict(times, **audit)


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    ap.add_argument("mode", choices=["lines", "insert", "attributes", "move"])
    ap.add_argument("size", type=int, choices=(1000, 10000))
    args = ap.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Invalid run name")
    if args.mode != "lines" and args.size > 1000:
        ap.error("At most 1000 block references per transaction")
    name = f"perf-{args.run}-{args.mode}-{args.size}-{uuid4().hex}.jsonl"
    print(name, flush=True)
    with (ROOT / "reports/runs" / name).open("x", encoding="utf8") as out:
        bench = Benchmark(args.run, args.pid, args.session, out)
        with bench.cad:
            bench.start(args.mode, args.size)
            results = [bench.trial(i) for i in range(4)][1:]
            bench.log("pass", {"warmup": 1, "rounds": 3,
                              "median": {k: statistics.median(v[k] for v in results) for k in results[0]},
                              "max": {k: max(v[k] for v in results) for k in results[0]}})
            print("PASS", args.mode, args.size)
