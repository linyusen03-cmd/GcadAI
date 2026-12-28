"""A-only extensions for regression3. Must enter through its controlled fixture guard."""

from copy import deepcopy
from hashlib import sha256
import json
import math
import struct
import time
from uuid import uuid4

from gcadai import make_request
from gcadai.operations import Operations
from gcad_engineering.session import Drawing
from gcad_engineering.geometry import centers
from mdi import require


def signature(value):
    return sha256(json.dumps(value, sort_keys=True, allow_nan=False, separators=(",", ":")).encode()).hexdigest()


def curves(site):
    site.begin()
    specs = [
        dict(type="Line", layer="0", start=[0, 0, 0], end=[80, 0, 0]),
        dict(type="Polyline", layer="0", vertices=[[0, 300, 0], [200, 300, 0], [400, 300, 0]],
             closed=False, bulges=[1, 0, 0], widths=[[4, 6], [6, 8], [0, 0]]),
        dict(type="Polyline", layer="0", vertices=[[0, 0, 0], [300, 400, 0], [140, 520, 0], [-160, 120, 0]],
             closed=True),
        dict(type="Circle", layer="0", center=[-350, 250, 5], radius=10),
    ]

    def rows():
        current = site.read("query_entities")["entities"]
        native = site.lab("status")["model"]
        require([r["handle"] for r in current] == [v["handle"] for v in native["entities"]], "Independent handles")
        site.log("snapshot", current)
        return current

    def seed():
        _, receipt = site.batch("create_entities_batch", dict(entities=specs))
        result = rows()
        require(receipt["handles"] == [r["handle"] for r in result], "Handle mismatch")
        line, path, rect, circle = result
        data = centers([circle, rect, path], tolerance=1e-7)
        site.log("centers", data)
        require([(r.get("x"), r.get("y"), r.get("z")) for r in data[:2]] == [(-350, 250, 5), (70, 260, 0)]
                and data[2]["row"] == 3 and data[2]["error"] and math.isclose(rect["area"], 100000), "Wrong center")
        require(line["end"] == [80, 0, 0] and path["widths"] == specs[1]["widths"]
                and math.isclose(path["length"], math.pi*100+200), "Unexpected seed")
    site.step("arc_widths", ["Q02", "D01", "T04"], seed)
    originals = rows()

    def pin(i):
        return {k: originals[i][k] for k in ("handle", "etag")}

    def edit(transform):
        if transform:
            args = dict(operations=[dict(op="rotate", targets=[pin(0)], center=[0, 0, 0], angle=90),
                                    dict(op="scale", targets=[pin(1)], center=[0, 300, 0], factor=2)])
        else:
            args = dict(updates=[dict(**pin(1), set=dict(vertices=[[0, 300, 0], [200, 300, 0], [475, 300, 0]]))])
        ref, _ = site.batch("update_entities_batch", args)
        result = rows()
        line, path, _, _ = result
        factor = 2 if transform else 1
        require(result[2:] == originals[2:] and path["bulges"] == [1, 0, 0]
                and path["widths"] == [[4*factor, 6*factor], [6*factor, 8*factor], [0, 0]]
                and math.isclose(path["length"], (math.pi*100+200)*factor+(0 if transform else 75))
                and path["vertices"][-1] == [800 if transform else 475, 300, 0]
                and math.dist(line["end"], [0, 80, 0] if transform else [80, 0, 0]) < 1e-7,
                "Vertex, bulge, direction, width or protected item mismatch")
        site.undo(ref)
        require(rows() == originals, "Curve rollback")
    site.step("vertices", ["E01"], lambda: edit(False))
    site.step("transform", ["E01"], lambda: edit(True))

    def large_wcs():
        start = [356789123.125, 3123456789.875, 120.5]
        end = [356789223.375, 3123456839.75, 125.75]
        ref, receipt = site.batch("create_entities_batch", {"entities": [
            dict(type="Line", layer="0", start=start, end=end)]})
        after = rows()
        native = site.lab("status")["model"]["entities"][-1]
        require(len(after) == 5 and after[:-1] == originals and receipt["handles"] == [after[-1]["handle"]]
                and native["handle"] == after[-1]["handle"] and native["feature"] == {"start": start, "end": end}
                and after[-1]["start"] == start and after[-1]["end"] == end, "WCS, elevation or protected entity")
        site.undo(ref)
        require(rows() == originals, "Large WCS undo failed")
    site.step("large_wcs", ["S02", "Q02", "D01"], large_wcs)


def blocks(site):
    site.begin()
    name = "M3_P0_ASSET"

    def scene():
        rows = Drawing(site.cad, site.path("A")).entities(page_size=500)
        return {row["handle"]: row for row in rows}

    def create(items):
        _, receipt = site.batch("create_entities_batch", dict(entities=items))
        require(len(receipt["handles"]) == len(items), "Insert count")
        return receipt["handles"]

    def spec(i):
        scale = 1.2 if i == 2 else 1
        return dict(type="BlockReference", name=name, layer="0", position=[100*(i % 40), 50*(i//40), 0],
                    rotation=[0, 15, 30][i] if i < 3 else 0, scale=[scale]*3,
                    attributes={"ID": f"ID-{i+1:04d}", "CAP": "2000"})

    def definition():
        # read_block.path includes the selected reference's own etag. Use an
        # untouched instance as the definition witness even when #1 is edited.
        return site.read("read_block", path=[handles[-1]])

    handles = []

    def start():
        marker, = create([dict(type="Line", layer="0", start=[0, 0, 0], end=[40, 0, 0])])
        seed = scene()[marker]
        attrs = [dict(tag=tag, position=[0, y, 0], height=3, text_style="Standard", layer="0", default=tag)
                 for tag, y in (("ID", 2), ("CAP", 8))]
        _, receipt = site.batch("create_block", dict(name=name, base_point=[0, 0, 0], attributes=attrs,
                                 targets=[dict(handle=marker, etag=seed["etag"])]))
        handles.extend(create([spec(0), spec(1)]))
        before = scene()
        handles.extend(create([spec(2)]))
        after = scene()
        require(all(after[h] == row for h, row in before.items()), "Existing insert changed")
        for i, h in enumerate(handles):
            r, expected = after[h], spec(i)
            require(r["position"] == expected["position"] and r["scale"] == expected["scale"] and
                    math.isclose(r["rotation"], expected["rotation"], abs_tol=1e-8), "Insert transform")
            for item in r["attributes"]:
                y = {"ID": 2, "CAP": 8}[item["tag"]] * expected["scale"][1]
                angle = math.radians(expected["rotation"])
                require(math.dist(item["position"], [i*100-y*math.sin(angle), y*math.cos(angle), 0]) < 1e-7
                        and item["text"] == expected["attributes"][item["tag"]], "Attribute transform")
        block = definition()
        site.log("definition", block)
        require(block["definition"] == receipt["definition"] and block["count"] == 3, "Wrong definition")
        for mode, window, wanted in (("within", [-10, -5, 75, 22], handles[:1]),
                                     ("crossing", [19, -1, 21, .1], handles[:1]),
                                     ("within", [19, -1, 21, .1], [])):
            result = site.read("query_entities", types=["BlockReference"], block_names=[name],
                               window=window, window_mode=mode, fields=["handle", "name", "position"])
            site.log("window", result)
            require([r["handle"] for r in result["entities"]] == wanted, "Window mismatch")
    site.step("three_instances", ["B01", "S05", "Q01"], start)

    tags = [dict(type="Text", layer="0", text=f"TX-{i+1} 2000kVA", position=[100*i, -20, 0], height=4)
            for i in (0, 1)]
    feeds = [dict(type="Polyline", layer="0", closed=False,
                  vertices=[[x, 0, 0], [x, -40, 0], [x+30, -40, 0]]) for x in (0, 100)]
    extra = create([spec(i) for i in range(3, 1000)] + tags + feeds)
    handles.extend(extra[:-4])
    tag, _, feed, _ = extra[-4:]
    baseline = scene()
    original_def = definition()
    require(len(baseline) == 1005 and len(set(handles)) == 1000, "Seed count")
    for i, h in enumerate(handles):
        require({a["tag"]: a["text"] for a in baseline[h]["attributes"]} == spec(i)["attributes"], "Initial ID")
    site.log("initial", dict(handles=handles, digest=signature(baseline), definition=signature(original_def)))

    def apply(patches):
        updates = [dict(handle=h, etag=baseline[h]["etag"], set=change) for h, change in patches.items()]
        ref, receipt = site.batch("update_entities_batch", dict(updates=updates))
        now = scene()
        require(set(receipt["handles"]) == set(patches) and set(now) == set(baseline)
                and all(now[h] == r for h, r in baseline.items() if h not in patches)
                and definition() == original_def, "Non-target or definition changed")
        for h, patch in patches.items():
            expected = deepcopy(baseline[h])
            if "attributes" in patch:
                for a in expected["attributes"]:
                    a["text"] = patch["attributes"].get(a["tag"], a["text"])
                require(all(now[h][k] == v for k, v in expected.items() if k != "etag"), "Unexpected reference changes")
            else:
                require(all(now[h][k] == v for k, v in patch.items()), "Label or route mismatch")
        site.log("checked", dict(patches=patches, untouched=len(now)-len(patches), digest=signature(now),
                                 samples=[now[h] for h in list(patches)[:3]], definition=signature(original_def)))
        site.undo(ref)
        require(scene() == baseline and definition() == original_def, "Block restoration failed")

    site.step("attributes_200_of_1000", ["B02"],
              lambda: apply({h: dict(attributes={"ID": f"REV-{i+1:04d}"}) for i, h in enumerate(handles[:200])}))
    site.step("capacity_label_feeder", ["P04"],
              lambda: apply({handles[0]: dict(attributes={"CAP": "2500"}), tag: dict(text="TX-1 2500kVA"),
                             feed: dict(vertices=[[0, 0, 0], [0, -60, 0], [30, -60, 0]])}))


def recovery(site):
    import _winapi
    from gcadai.transport import Pipe, _wait
    from observer import exercise
    site.step("external_edits", ["S07"], lambda: exercise(site, erase=False))

    def lost_reply():
        cad, path = site.cad, site.path("A")
        ops = Operations(cad, path)
        original = ops.read("query_entities")["result"]["entities"]
        line, label = original
        require(line["end"] == [900, 180, 0] and label["text"] == "M2-B", "Observer seed")
        payload = dict(updates=[dict(handle=line["handle"], etag=line["etag"], set=dict(end=[940, 180, 0]))])
        plan = ops.validate("update_entities_batch", payload)
        req = make_request("apply", validationId=plan["validationId"],
                           **ops._fields("update_entities_batch", payload, write=True))
        ref = req["requestId"]
        site.log("dispatch", req)
        raw = json.dumps(req, ensure_ascii=False).encode()
        frame = struct.pack("<I", len(raw)) + raw
        channel = Pipe(cad.endpoint)
        try:
            deadline = time.monotonic() + 5
            channel._open(deadline)
            sent = _wait(*_winapi.WriteFile(channel._handle, frame, overlapped=True), deadline)
            require(sent == len(frame), "Incomplete request. Do not retransmit")
        finally:
            channel.close()
        site.log("disconnected", dict(requestId=ref, sent=sent, read=0))
        deadline = time.monotonic()+20
        while True:
            reply = cad.send(make_request("request_status", sessionId=site.session, referenceId=ref))
            if reply["ok"] and reply["data"]["phase"] == "done":
                break
            require(time.monotonic() < deadline, "Unknown outcome. Do not retransmit")
            time.sleep(.05)
        history = reply["data"]["result"]
        site.log("history", history)
        require(history["ok"] and history["committed"] and not history["saved"] and history["data"]["verified"]
                and cad.current(path)["pendingWriteId"] == ref, "Unverified original result")
        cad.reconnect()

        def verify(answer):
            after = Operations(cad, path).read("query_entities")["result"]["entities"]
            edited, other = after
            native = site.lab("status")["model"]
            require(answer == history and other == label and edited["end"] == [940, 180, 0]
                    and edited["handle"] == line["handle"] and edited["start"] == line["start"]
                    and native["count"] == 2 and native["entities"][0]["feature"]["end"] == edited["end"],
                    "Readback differs")
            site.log("readback", after)
        site.log("confirmed", cad.reconcile(ref, verify=verify))
        site.reject({**req, "validationId": uuid4().hex}, {"ID_CONFLICT"})
        require(not cad.current(path)["pendingWriteId"], "Original result unconfirmed")
    site.step("disconnect", ["S07"], lost_reply)
