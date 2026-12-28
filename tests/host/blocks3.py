"""B04/B05, controlled v2 on an authenticated disposable M3 Lab A only."""

import argparse
from hashlib import sha256
import json
from pathlib import Path
import re
import sys
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "src/gcadai-python"))
from gcadai import Client, GcadError, make_request
from gcadai.documents import comparing_document
from gcadai.operations import Operations

BLANK = "7B84A7298D7798465015FD8AEDC5214A056B885D93C7FA2F748FBDAA5706FF54"
BASE = [100, 200, 0]
FILES = ("export_selection", "save_as")
GATED = ("rename_block", *FILES)


def require(value, why):
    if not value:
        raise RuntimeError(why)


def digest(path):
    require(path.resolve(strict=True) == path and path.stat().st_nlink == 1, "Unexpected file")
    return sha256(path.read_bytes()).hexdigest().upper()


def run(a, stream):
    folder = ROOT / "sandbox/m2" / a.run
    path = folder / "A/同名测试.dwg"
    ready = folder / "lab/ready.json"
    require(ready.resolve(strict=True) == ready and json.loads(ready.read_text(encoding="utf-8"))["pid"] == a.pid
            and digest(path) == BLANK, "Wrong fixture or process")
    paths = {"export_selection": folder / "B05-selection.dwg", "save_as": folder / "B05-full.dwg"}
    exports = [] if a.case == "blocks" else ["export_selection"] if a.selection_only else list(FILES)
    require(all(not paths[m].exists() and not paths[m].is_symlink() for m in exports), "Output exists")

    def record(stage, value):
        stream.write(json.dumps(dict(stage=stage, data=value), ensure_ascii=False, allow_nan=False) + "\n")
        stream.flush()

    class Recorded(Client):
        def send(self, request, **options):
            tracked = request["action"] in ("validate", "apply", "undo", "document", "preview")
            if tracked:
                record("request", request)
            result = super().send(request, **options)
            if tracked or not result["ok"]:
                record("reply", result)
            return result

    with Recorded.connect(pid=a.pid, session_id=a.session, timeout=90) as cad:
        cap = cad.call("capabilities")
        record("capabilities", cap)
        require(cap["controlledWrite"] and not cap["inspectionOnly"] and not cap["testPaths"]
                and not cap["autoSave"] and not cap["sandboxOnly"] and cap["protocol"] == 2, "Wrong endpoint")
        first = cad.current(path)
        record("initial", first)
        doc_id = first["active"]["target"]["documentId"]

        def active():
            s = cad.current(path)
            current = s["active"]
            require(current["target"]["documentId"] == doc_id and current["documentCount"] == len(s["documents"]) == 1
                    and current["writeEnabled"] and current["unit"] == "mm" and not current["cmdActive"]
                    and current["target"]["space"] == "model" and not s["blocked"] and not s["pendingWriteId"]
                    and digest(path) == BLANK, "A binding or source changed")
            return current

        def read(method, **fields):
            return Operations(cad, path).read(method, fields)["result"]

        def scene():
            page = read("query_entities")
            catalog = read("catalog")
            require(page["next_offset"] is None and not catalog["truncated"], "Incomplete model")
            return {r["handle"]: r for r in page["entities"]}, sorted(catalog["static_blocks"])

        require(active()["dbmod"] == 0 and not scene()[0], "Expected a clean, empty A")

        def deny(method, fields, code):
            before = active(), scene()
            try:
                Operations(cad, path).validate(method, fields)
            except GcadError as exc:
                require(exc.response["code"] == code, str(exc))
            else:
                raise RuntimeError("Unexpected validation success")
            require((active(), scene()) == before, "Rejected operation changed A")

        def submit(method, payload, verify, *, undo=False):
            state, before = active(), scene()
            op = Operations(cad, path)
            plan = op.validate(method, payload)
            p = plan["preview"]
            require(p["dry_run"] and not p["committed"] and p["affected_count"] > 0 and active() == state
                    and scene() == before, "Validation changed A")
            approval = None
            if method in GATED:
                require(plan["approvalRequired"] and method in cap["approvalMethods"], "Missing authorization")
                if method == "rename_block":
                    require(set(p["references"]) == set(cloned_refs), "Unapproved rename impact")
                else:
                    require(p["destination"] == str(paths[method]) and not paths[method].exists(), "Wrong output")
                approval = dict(decision="approve_once", expectedPath=str(path), method=method,
                                validationId=plan["validationId"], previewDigest=plan["previewDigest"])
            ref = uuid4().hex

            def check(reply):
                record("commit", reply)
                receipt = reply["data"]["receipt"]
                after = scene()
                record("readback", after)
                require(reply["committed"] and reply["saved"] is (method in FILES) and reply["data"]["verified"]
                        and receipt["plan_id"] == plan["validationId"] and digest(path) == BLANK, "Wrong receipt")
                verify(receipt, before, after)

            reply = op.apply(plan["validationId"], request_id=ref, verify=check, approval=approval)
            require(reply["ok"] and not reply.get("replayed"), str(reply))
            receipt = reply["data"]["receipt"]
            if undo:
                require(cad.current(path)["undoableRequestId"] == ref, "Undo expired")

                def restored(answer):
                    require(answer["data"]["verified"] and answer["data"]["undone"] and scene() == before,
                            "Undo mismatch")
                    record("restored", before)

                answer = cad.send(make_request("undo", target=active()["target"], referenceId=ref), verify=restored)
                require(answer["ok"] and not answer.get("replayed"), "Undo not confirmed")
            return receipt

        def create(items):
            def check(r, before, after):
                require(set(r["handles"]) == after[0].keys() - before[0].keys()
                        and all(after[0][k] == v for k, v in before[0].items()) and before[1] == after[1],
                        "Other entities changed")
                for h, item in zip(r["handles"], items, strict=True):
                    row = after[0][h]
                    require(row["type"] == item["type"] and row["layer"] == item["layer"], "Wrong geometry type")
                    if "attributes" in item:
                        require({v["tag"]: v["text"] for v in row["attributes"]} == item["attributes"],
                                "Wrong visible attributes")
            return submit("create_entities_batch", dict(entities=items), check)["handles"]

        def targets(handles):
            rows = scene()[0]
            return [dict(handle=h, etag=rows[h]["etag"]) for h in handles]

        def created(r, before, after):
            require(before[0] == after[0] and set(after[1]) == set(before[1]) | {r["name"]}
                    and r["base_point"] == BASE and r["definition"] == r["handles"][0], "Definition scope")

        source = create([
            dict(type="Line", layer="0", start=BASE, end=[140, 200, 0], color_index=3),
            dict(type="Line", layer="0", start=BASE, end=[100, 218, 0]),
            dict(type="Text", layer="0", position=[104, 204, 0], text="PV", height=2.5, text_style="Standard"),
            dict(type="Line", layer="0", start=[100, 218, 0], end=[140, 218, 0], color_index=4)])
        attrs = [dict(tag="ID", default="PV-00", layer="0", height=2.5, position=[105, 209, 0], text_style="Standard")]
        plain_args = dict(name="M3_FRAME", targets=targets(source[:3]), base_point=BASE)
        if a.case != "export":
            plain = submit("create_block", plain_args, created)
            require(len(plain["member_handles"]) == 3, "Three original entities required")
            deny("create_block", plain_args, "BLOCK_EXISTS")
            clone_args = dict(source_name=plain["name"], source_definition=plain["definition"], name="M3_COPY")
            submit("copy_block", clone_args, created, undo=True)
            clone = submit("copy_block", clone_args, created)
            require(set(clone["member_handles"]).isdisjoint(plain["member_handles"]), "Shared members")
            cloned_refs = create([dict(type="BlockReference", name=clone["name"], layer="0", position=[x, 125, 0])
                                  for x in (175, 250)])

            def renamed(r, before, after):
                require(r["definition"] == clone["definition"] and "M3_COPY" not in after[1]
                        and "M3_ALIAS" in after[1] and before[0].keys() == after[0].keys(), "Rename mismatch")
                for k, row in before[0].items():
                    actual = after[0][k]
                    if k not in cloned_refs:
                        require(actual == row, "Rename touched unrelated object")
                    else:
                        require(actual["name"] == actual["definition"] == "M3_ALIAS"
                                and all(actual[f] == row[f] for f in row if f not in ("etag", "name", "definition")),
                                "Rename changed insert")

            submit("rename_block", dict(source_name=clone["name"], source_definition=clone["definition"],
                                        name="M3_ALIAS"), renamed, undo=True)

        single = submit("create_block", dict(name="M3_SINGLE", base_point=BASE, targets=targets(source[:3]),
                                              attributes=attrs), created)
        dual = submit("create_block", dict(name="M3_DOUBLE", base_point=BASE, targets=targets(source),
                                            attributes=attrs), created)
        inserts = create([dict(type="BlockReference", name=block["name"], position=pos, layer="0", rotation=angle,
                               scale=[1.2, 1.2, 1.2], attributes={"ID": label})
                          for block, pos, angle, label in [(single, [180, 200, 0], 0, "PV-01"),
                                                            (single, [260, 200, 0], 15, "PV-02"),
                                                            (dual, [350, 200, 0], 30, "PV-03")]])
        one = read("read_block", path=[inserts[0]])
        record("block", one)
        require(one["count"] == 4 and one["definition"] == single["definition"]
                and any(m["local"]["type"] == "Line" and m["wcs_points"]["start"] == [180, 200, 0]
                        for m in one["members"]), "Wrong base point or definition")
        if a.case != "export":
            for index, block, count in ((0, dual, 5), (2, single, 4)):
                h = inserts[index]

                def switched(r, before, after):
                    require(r["handles"] == [h] and before[1] == after[1] and before[0].keys() == after[0].keys()
                            and all(row == after[0][k] for k, row in before[0].items() if k != h), "Other insert changed")
                    row = after[0][h]
                    require(row["name"] == block["name"] and all(row[f] == before[0][h][f]
                            for f in row if f not in ("etag", "definition", "name")), "Transform/attributes changed")
                    actual = read("read_block", path=[h])
                    record("switched", actual)
                    require(actual["count"] == count and actual["definition"] == block["definition"], "Wrong target")

                submit("switch_blocks", dict(name=block["name"], definition=block["definition"],
                                             targets=targets([h])), switched, undo=True)
        if a.preview:
            before = scene()
            view = cad.call("preview", target=active()["target"], coordinates=dict(frame="WCS", unit="mm", angleUnit="deg"),
                            window=[80, 105, 425, 270], timeout=120)
            record("png", dict(view, sha256=digest(Path(view["path"]))))
            require(scene() == before, "Preview changed A")

        for method in exports:
            dest = paths[method]
            selection = [inserts[0], source[2]]
            expected = selection if method == "export_selection" else list(scene()[0])
            payload = (dict(destination=str(dest), base_point=BASE, targets=targets(selection))
                       if method == "export_selection" else dict(destination=str(dest), confirm_all_changes=True))

            def saved(r, before, after):
                require(r["mode"] == method and r["disk_verified"] and not r["source_saved"]
                        and r["destination"] == str(dest) and r["sha256"] == digest(dest) and before == after
                        and r["affected_count"] == len(expected), "File export mismatch")
                if method == "export_selection":
                    require(r["base_point"] == BASE and r["blocks"] == ["M3_SINGLE"]
                            and "Standard" in r["text_styles"], "Dependencies or INSBASE mismatch")

            source_state = active()
            submit(method, payload, saved)
            deny(method, payload, "OUTPUT_EXISTS")
            before = scene()
            with comparing_document(cad, path, dest, open_read_only=True, close_temporary=True) as disk:
                copied = disk.read("query_entities")["result"]["entities"]
                record("reopened", copied)
                require(len(copied) == len(expected), "Unexpected exported objects")
                if method == "export_selection":
                    ins = next(row for row in copied if row["type"] == "BlockReference")
                    members = disk.read("read_block", {"path": [ins["handle"]]})["result"]
                    require(ins["name"] == "M3_SINGLE" and ins["position"] == [180, 200, 0]
                            and ins["attributes"][0]["text"] == "PV-01" and members["count"] == 4
                            and any(row.get("text") == "PV" and row["text_style"] == "Standard" for row in copied),
                            "Lost selected geometry, style or block dependencies")
            require(scene() == before and active()["dbmod"] == source_state["dbmod"], "A changed after reopening")
        record("pass", dict(case=a.case, exports=exports, final=active(), original=digest(path)))


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--run", required=True)
    p.add_argument("--pid", required=True, type=int)
    p.add_argument("--session", required=True)
    p.add_argument("--case", choices=("blocks", "export", "both"), required=True)
    p.add_argument("--selection-only", action="store_true")
    p.add_argument("--preview", action="store_true")
    args = p.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", args.run), "Wrong M3 run name")
    output = ROOT / "reports/runs" / f"blocks3-{args.run}-{uuid4().hex}.jsonl"
    print(output, flush=True)
    with output.open("x", encoding="utf-8") as stream:
        run(args, stream)
    print("PASS", args.case)


if __name__ == "__main__":
    main()
