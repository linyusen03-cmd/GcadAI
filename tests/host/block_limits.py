"""Read and validate only. Check rejection before native object creation on isolated E."""
import argparse
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from mdi import ROOT, Case, require
from gcadai import GcadError
from gcadai.operations import Operations
from perf_batches import block


def run(test):
    cap = test.cad.call("capabilities")
    require(cap["maxBlockReferences"] == 1000 and cap["maxBlockAttributes"] == 2000, "Incompatible host policy")
    path = test.path("E")
    state = test.cad.current(path)
    require(state["active"]["writeEnabled"] and state["active"]["dbmod"] == 0 and
            state["active"]["unit"] == "mm" and not state["pendingWriteId"], "Need fresh E")
    audit = test.lab("status")["model"]
    require(audit["count"] == 1002 and audit["attributeCount"] == 1000, "Wrong E")
    ops = Operations(test.cad, path)
    for count in (1000, 1001, 10000):
        items = [block(i) for i in range(count)]
        if count == 1001:
            # Without explicit values the definition still creates both default attributes.
            for row in items:
                row["type"] = "INSERT"
                del row["attributes"]
        try:
            plan = ops.validate("create_entities_batch", {"entities": items})
        except GcadError as e:
            test.log("rejected", {"count": count, "response": e.response})
            require(count > 1000 and e.response["code"] == "BATCH_LIMIT"
                    and e.response["committed"] is False and not e.response["saved"], "Unexpected rejection")
        else:
            view = plan["preview"]
            require(count == 1000 and view["dry_run"] and not view["committed"]
                    and view["affected_count"] == 1000 and view["attribute_count"] == 2000, "Unsafe preflight")
            test.log("accepted-preview", view)
        after = test.cad.current(path)
        require(state["active"] == after["active"] and not after["pendingWriteId"]
                and test.lab("status")["model"]["digest"] == audit["digest"], "Model changed")
        print(count, "preview" if count == 1000 else "BATCH_LIMIT", flush=True)
    test.log("pass", {"count": 1002, "committed": False})
    print("PASS block_limits")


if __name__ == "__main__":
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--run", required=True)
    ap.add_argument("--pid", type=int, required=True)
    ap.add_argument("--session", required=True)
    args = ap.parse_args()
    require(re.fullmatch("[a-zA-Z0-9_-]{1,64}", args.run), "Invalid run name")
    file = ROOT / "reports/runs" / f"block-limits-{args.run}-{uuid4().hex}.jsonl"
    print(file, flush=True)
    with file.open("x", encoding="utf8") as out:
        test = Case(args.run, args.pid, args.session, out)
        with test.cad:
            run(test)
