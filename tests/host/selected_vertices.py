"""T07. Consume this activation's original native multi-selection, trace labels and undo once."""
import argparse
import csv
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import ROOT, Case, require
from gcadai import make_request
from gcadai.operations import Operations
from gcad_engineering.geometry import number_vertices, vertex_csv


def run(test, selection, report):
    require(re.fullmatch(rf"input-{test.run}-selection-[a-f0-9]{{32}}\.jsonl", selection), "Selection file")
    file = report.parent / selection
    require(file.resolve(strict=True) == file and file.is_file(), "Not an original selection")
    events = [json.loads(s) for s in file.read_text(encoding="utf8").splitlines()]
    require(events and events[-1]["stage"] == "pass" and events[-1]["data"] == "selection",
            "Selection did not pass")
    reply, = [e["data"] for e in events if e["stage"] == "response"]
    initial, = [e["data"] for e in events if e["stage"] == "initial"]
    path = test.path("A")
    cad = test.cad
    state = cad.current(path)["active"]
    target = state["target"]
    require(state["writeEnabled"] and state["unit"] == "mm" and not state["isReadOnly"] and
            state["cmdActive"] == 0 and reply["processId"] == test.pid and reply["ok"] and
            reply["data"]["kind"] == "selection" and all(reply[k] == v for k, v in target.items()),
            "Not the same selection, session or drawing")
    ops = Operations(cad, path)
    require(ops.read("query_entities")["result"]["entities"] == initial and len(initial) == 2 and
            all(r["type"] == "Polyline" and r["layer"] == "0" and len(r["vertices"]) == 3 for r in initial) and
            [r["closed"] for r in initial] == [False, True], "Need the exact original pair")
    handles = reply["data"]["value"]
    require(len(handles) == 2 and set(handles) == {r["handle"] for r in initial}, "Stale selection")
    # ALL can return reverse database order. This fixture explicitly numbers the open polyline first.
    records, labels = number_vertices(initial, layer="0", height=30, offset=(18, 30, 0))
    require([r["number"] for r in records] == list(range(1, 7)) and
            [[r["x"], r["y"], r["z"]] for r in records] == [p for row in initial for p in row["vertices"]],
            "Vertex count or axis order")
    require([r["text"] for r in labels] == ["L1-1", "2", "3", "L2-4", "5", "6"], "Numbering")
    destination = report.with_suffix(".csv")
    with destination.open("x", encoding="utf-8-sig", newline="") as stream:
        stream.write(vertex_csv(records))
    with destination.open(encoding="utf-8-sig", newline="") as stream:
        require(list(csv.DictReader(stream)) == [{k: str(v) for k, v in row.items()} for row in records], "CSV")
    test.log("source", dict(file=selection, reply=reply, output=destination.name, records=records))
    cursor = cad.call("subscribe", target=target)["sequence"]
    plan = ops.validate("create_entities_batch", dict(entities=labels))
    test.log("preview", plan)
    require(plan["preview"]["affected_count"] == 6 and test.lab("status")["model"]["count"] == 2,
            "Preflight affected source")
    ref = uuid4().hex
    test.log("pending", dict(target=target, requestId=ref))

    def verify(response):
        test.log("commit", response)
        after = Operations(cad, path).read("query_entities")["result"]["entities"]
        test.log("after", after)
        index = {r["handle"]: r for r in after}
        require(response["committed"] and not response["saved"] and response["data"]["verified"] and
                len(index) == 8 and all(index[row["handle"]] == row for row in initial), "Source changed")
        for h, spec in zip(response["data"]["receipt"]["handles"], labels, strict=True):
            require(all(index[h][k] == v for k, v in spec.items()), f"Unexpected label {h}")

    result = ops.apply(plan["validationId"], request_id=ref, verify=verify)
    require(result["ok"] and cad.current(path)["undoableRequestId"] == ref, "Undo lease")
    additions = cad.call("changes", target=target, since=cursor)
    test.log("added", additions)
    request = make_request("undo", target=target, referenceId=ref)
    test.log("undo_request", request)
    answer = cad.send(request)
    test.log("undo", answer)
    require(answer["ok"] and answer["data"]["verified"] and
            Operations(cad, path).read("query_entities")["result"]["entities"] == initial, "Undo mismatch")
    removed = cad.call("changes", target=target, since=additions["sequence"])
    test.log("removed", removed)
    expected = set(result["data"]["receipt"]["handles"])
    for page, source, kind, request_id in ((additions, "plugin", "added", ref),
                                           (removed, "undo", "deleted", request["requestId"])):
        batch, = page["changes"]
        require(not page["requiresReread"] and batch["source"] == source and batch["requestId"] == request_id
                and len(batch["objects"]) == len(expected)
                and {(o["handle"], o["kind"]) for o in batch["objects"]} == {(h, kind) for h in expected},
                "Delta mismatch")
    test.log("pass", {"numbers": 6, "restored": 2})
    print("PASS", destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--selection", required=True)
    opts = parser.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", opts.run), "Run name")
    log = ROOT / "reports/runs" / f"vertices-{opts.run}-{uuid4().hex}.jsonl"
    print(log, flush=True)
    with log.open("x", encoding="utf-8") as output:
        case = Case(opts.run, opts.pid, opts.session, output)
        with case.cad:
            run(case, opts.selection, log)
