"""Run a bounded synthetic creation/readback/U round in the authorized A fixture only."""

import argparse
import hashlib
import json
from pathlib import Path
import statistics
import sys
import time
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(ROOT / "tests/host"), str(ROOT / "src/gcadai-python")]
from geometry import Geometry
from mdi import require
from gcadai.operations import Operations


def measure(case, number):
    t = time.monotonic
    require(case.state()["active"]["writeEnabled"], "Test write unavailable")
    baseline = case.read("query_entities", limit=128)
    require(baseline["count"] in (0, 100) and (not baseline["count"] or
            all(row["type"] == "Circle" for row in baseline["entities"])), "Synthetic circles only")
    ids = {row["handle"] for row in baseline["entities"]}
    items = [{"type": "Circle", "layer": "0", "center": [1000000+500*(i % 250), 2000000+500*(i//250), 0],
              "radius": 95+i % 3} for i in range(number)]
    start = t()
    oo = Operations(case.cad, case.path("A"))
    plan = oo.validate("create_entities_batch", {"entities": items})
    pre = t() - start
    require(plan["preview"]["affected_count"] == number and case.count() == len(ids), "Incorrect preview")
    case.log("preview", {"plan": plan, "seconds": pre})
    current = case.state()
    require(current["active"]["writeEnabled"] and current["active"]["target"] == case.target, "Target changed")
    rid = uuid4().hex
    case.log("dispatch", {"id": rid, "count": number, "target": case.target})
    start = t()
    reply = oo.apply(plan["validationId"], request_id=rid)
    write = t() - start
    case.log("commit", reply)
    require(reply["ok"] and reply["committed"] and not reply["saved"] and reply["data"]["verified"],
            f"Write stopped {reply['code']} {reply['message']}")
    handles = reply["data"]["receipt"]["handles"]
    require(len(handles) == len(set(handles)) == number and not set(handles) & ids, "Handle count")
    require(case.state()["active"]["dbmod"] & 1, "Missing DBMOD")
    start = t()
    query = Operations(case.cad, case.path("A"))
    results, offset = {}, 0
    pages = 0
    while offset is not None:
        data = query.read("query_entities", {"types": ["Circle"], "fields": ["center", "radius", "layer"],
                                            "limit": 5000, "offset": offset})["result"]
        require(data["count"] == number+len(ids), "Count drift")
        pages += 1
        for row in data["entities"]:
            require(row["handle"] not in results, "Duplicate handle")
            results[row["handle"]] = row
        offset = data["next_offset"]
    require(set(results) == set(handles) | ids, "Missing handles")
    for h, expected in zip(handles, items, strict=True):
        require(results[h] == {"handle": h, **expected}, f"Mismatch {h}")
    for old in baseline["entities"]:
        require(all(old[k] == v for k, v in results[old["handle"]].items()), "Existing geometry changed")
    verify = t() - start
    start = t()
    stats = query.read("query_entities", {"types": ["Circle"], "stats": {"field": "radius", "range": [95, 97],
                                                                         "sample_limit": 3}})["result"]
    read = t() - start
    require(stats["stats"]["valid"] == number+len(ids) and stats["stats"]["outside"] == len(ids), "Statistics")
    case.log("verified", dict(pages=pages, count=len(results), stats=stats,
                              digest=hashlib.sha256(json.dumps(results, sort_keys=True).encode()).hexdigest()))
    start = t()
    case.undo(rid)
    undo = t() - start
    require(case.read("query_entities", limit=128) == baseline, "After U mismatch")
    case.expect("A")
    record = dict(count=number, validated_s=pre, applied_s=write, paged_verified_s=verify, stats_s=read, undo_s=undo)
    case.log("round", record)
    print(record, flush=True)
    return record


def main():
    p = argparse.ArgumentParser()
    p.add_argument("--run", required=True)
    p.add_argument("--pid", type=int, required=True)
    p.add_argument("--session", required=True)
    p.add_argument("--size", type=int, choices=[1000, 10000, 41768], required=True)
    p.add_argument("--repeat", type=int, choices=[1, 3], default=1)
    args = p.parse_args()
    require(args.run.isascii() and args.run.replace("-", "").replace("_", "").isalnum(), "Run name")
    log = ROOT / "reports" / "runs" / f"scale-{args.run}-{args.size}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as out:
        case = Geometry(args.run, args.pid, args.session, out)
        with case.cad:
            case.cad.timeout = 180
            case.target, _ = case.expect("A")
            if args.repeat > 1:
                case.log("warmup", measure(case, args.size))
            runs = [measure(case, args.size) for _ in range(args.repeat)]
            case.log("pass", {"rounds": len(runs),
                             "median": {k: statistics.median(v[k] for v in runs) for k in runs[0]},
                             "slowest": {k: max(v[k] for v in runs) for k in runs[0]}})
    print("PASS", args.size)


if __name__ == "__main__":
    main()
