"""Build a synthetic 100,000-object fixture in memory. Inspect each object and restore each update once."""
import argparse
from hashlib import sha256
import json
from pathlib import Path
import statistics
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from mdi import Case, require
from gcadai.operations import Operations


def center(i):
    return [36000000 + 500 * (i % 500), 3260000 + 500 * (i // 500), 0]


class Large(Case):
    def state(self):
        state = self.cad.current(self.path("B"))
        require(state["sandboxOnly"] and state["active"]["target"] == self.target and
                state["active"]["cmdActive"] == 0 and state["active"]["writeEnabled"] and
                state["active"]["unit"] == "mm", "Wrong test document")
        return state

    def method(self):
        return Operations(self.cad, self.path("B"))

    def query(self, **args):
        return self.method().read("query_entities", args)["result"]

    def write(self, method, data):
        before = self.state()["active"]
        ops = self.method()
        t = time.perf_counter()
        pre = ops.validate(method, data)
        validated = time.perf_counter() - t
        require(before == self.state()["active"], "Invalidated preview")
        rid = uuid4().hex
        self.log("preflight", dict(requestId=rid, preview=pre, validated_s=validated))
        t = time.perf_counter()
        reply = ops.apply(pre["validationId"], request_id=rid)
        applied = time.perf_counter() - t
        self.log("reply", {"reply": reply, "applied_s": applied})
        require(reply["ok"] and reply["committed"] and not reply["saved"] and reply["data"]["verified"],
                "Stop at " + rid + " " + reply.get("code", "?"))
        receipt = reply["data"]["receipt"]
        require(self.state()["active"]["dbmod"] & 1 and receipt["affected_count"] == pre["preview"]["affected_count"],
                "Write not verified")
        return rid, receipt["handles"], validated, applied

    def init(self):
        self.cad.timeout = 180
        self.target, initial = self.expect("B")
        require(len(initial) == 1 and initial[0]["layer"] == "M2_B", "Not the fresh B fixture")
        self.marker = initial[0]["handle"]
        self.index = {}
        for n in [49999, 50000]:
            base = len(self.index)
            rows = [{"type": "Circle", "center": center(i), "layer": "0", "radius": 100}
                    for i in range(base, base + n)]
            rid, handles, pre, applied = self.write("create_entities_batch", {"entities": rows})
            self.index.update({h: base + i for i, h in enumerate(handles)})
            require(len(handles) == n and len(self.index) == base + n and self.marker not in self.index, "Lost handles")
            summary = self.query(summary=True, count_only=True)
            require(summary["count"] == len(self.index) + 1 and summary["by_layer"] == {"0": len(self.index), "M2_B": 1},
                    "Summary mismatch")
            self.log("count", summary)
            print("created", n, "total", summary["count"], "commit", round(applied, 3), flush=True)

    def full_read(self, changed=False):
        ops = self.method()
        expected = 100000
        keys = set()
        checksum = sha256()
        total_seconds = 0
        for offset in range(0, expected, 5000):
            start = time.perf_counter()
            page = ops.read("query_entities", {"fields": ["center", "radius", "layer", "start", "end"],
                                               "offset": offset, "limit": 5000})["result"]
            total_seconds += time.perf_counter() - start
            require(page["count"] == expected and page["offset"] == offset and len(page["entities"]) == 5000
                    and page["next_offset"] == (offset + 5000 if offset + 5000 < expected else None), "Incomplete page")
            for row in page["entities"]:
                h = row["handle"]
                require(h not in keys, "Duplicate handle")
                keys.add(h)
                if h == self.marker:
                    require(row["type"] == "Line" and row["layer"] == "M2_B" and row["start"] == [2000, 0, 0]
                            and row["end"] == [2000, 500, 0], "Marker changed")
                else:
                    i = self.index[h]
                    require(row["type"] == "Circle" and row["layer"] == "0" and row["center"] == center(i)
                            and row["radius"] == (125 if changed and i < 10000 else 100), f"Unexpected geometry {h}")
                checksum.update(json.dumps(row, sort_keys=True, separators=(",", ":")).encode())
        require(keys == set(self.index) | {self.marker}, "Missing objects")
        result = dict(changed=changed, pageSeconds=total_seconds, count=len(keys), pages=20, digest=checksum.hexdigest())
        self.log("read", result)
        print("verified", len(keys), "objects", round(total_seconds, 3), "s", flush=True)
        return result

    def update(self):
        targets = list(self.index.keys())[:10000]
        ops = self.method()
        rows = []
        for i in range(0, 10000, 5000):
            page = ops.read("query_entities", {"fields": ["etag", "radius"], "limit": 5000,
                                               "handles": targets[i:i+5000]})["result"]
            rows.extend(page["entities"])
        require(set(targets) == {r["handle"] for r in rows} and all(r["radius"] == 100 for r in rows), "Source drift")
        changes = [{"handle": r["handle"], "etag": r["etag"], "set": {"radius": 125}} for r in rows]
        ref, handles, pre, applied = self.write("update_entities_batch", {"updates": changes})
        require(set(handles) == set(targets) and len(handles) == 10000, "Wrong update set")
        self.full_read(True)
        require(self.state()["undoableRequestId"] == ref, "Expired U")
        start = time.perf_counter()
        r = self.cad.call("undo", target=self.target, referenceId=ref)
        elapsed = time.perf_counter() - start
        require(r["verified"] and r["undone"], "U failed")
        self.log("undo", r)
        restored = self.full_read(False)
        require(restored["digest"] == self.initial["digest"], "Nonidentical recovery")
        return dict(verify_read_s=restored["pageSeconds"], validate_s=pre, commit_s=applied, undo_s=elapsed)

    def measure(self):
        self.init()
        self.initial = self.full_read()
        self.log("warmup", self.update())
        rounds = [self.update() for _ in range(3)]
        for k in ("median", "slowest"):
            function = statistics.median if k == "median" else max
            summary = {field: function(r[field] for r in rounds) for field in rounds[0]}
            self.log(k, summary)
            print(k, summary)
        self.log("pass", {"rounds": rounds, "state": self.state()})


if __name__ == "__main__":
    ap = argparse.ArgumentParser()
    ap.add_argument("--pid", required=True, type=int)
    ap.add_argument("--session", required=True)
    ap.add_argument("--run", required=True)
    ap.add_argument("action", choices=["measure"])
    opts = ap.parse_args()
    require(opts.run.isascii() and opts.run.replace("-", "").replace("_", "").isalnum(), "Invalid run name")
    file = ROOT / "reports" / "runs" / f"large-{opts.run}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf-8") as output:
        case = Large(opts.run, opts.pid, opts.session, output)
        with case.cad:
            case.measure()
