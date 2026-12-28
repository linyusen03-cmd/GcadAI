"""Isolated .NET only. One 1000-reference / 2000-attribute batch at a time."""

from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_common import clock, fingerprint, require
from bench_tags import N, NAME, expected, specification, trial
from bench_net import Net, Client


def run(t, net):
    mode = t.args.case

    def blocks():
        fields = ["position", "name", "attributes", "layer"]
        if mode != "read":
            fields.append("etag")
        return net.d.entities(types=["BlockReference"], fields=fields,
                              page_size=5000)

    def data(rows):
        return {r["handle"]: (r["name"], r["layer"], tuple(r["position"]),
                tuple(sorted((a["tag"], a["text"], tuple(a["position"])) for a in r["attributes"]))) for r in rows}

    def untouched(seed):
        rows = net.d.entities(types=["Line"])
        require(rows == [seed] and net.d.result("query_entities", count_only=True)["count"] == N+1,
                "Unexpected seed or model count")

    if mode == "prepare":
        require(not t.ticket.exists() and net.state()["dbmod"] in (0, 4, 16, 20) and not net.d.entities(), "Fresh A required")
        line = dict(type="Line", layer=t.layer, start=[0, 0, 0], end=[40, 0, 0])
        net.write("create_entities_batch", dict(new_layers=[dict(name=t.layer, color_index=4)], entities=[line]), 1)
        seed, = net.d.entities()
        attrs = [dict(tag=tag, position=[0, y, 0], height=3, text_style="Standard", layer=t.layer, default=tag)
                 for tag, y in (("ID", 2), ("KEEP", 8))]
        net.write("create_block", dict(name=NAME, base_point=[0, 0, 0], attributes=attrs,
                                       targets=[dict(handle=seed["handle"], etag=seed["etag"])]), 4)
        entities = [specification(i, t.layer, "initial") for i in range(N)]
        _, receipt, _ = net.write("create_entities_batch", dict(entities=entities), N)
        baseline = data(blocks())
        require(set(receipt["handles"]) == set(baseline), "Wrong setup handles")
        untouched(seed)
        t.issue(dict(seed=seed, full=fingerprint(baseline, expected(t.layer, "initial"), handles=True),
                     dbmod=net.state()["dbmod"]))
        return

    source = t.load()
    original = blocks()
    before = data(original)
    target = expected(t.layer, mode)
    require(fingerprint(before, expected(t.layer, "initial"), handles=True) == source["full"], "Unexpected block fixture")
    untouched(source["seed"])
    if mode == "insert":
        payload = dict(entities=[specification(i, t.layer, "initial") for i in range(N, 2*N)])
    elif mode != "read":
        payload = dict(updates=[])
        for r in original:
            key, = [a["text"] for a in r["attributes"] if a["tag"] == "ID"]
            patch = dict(delta=[7, 11, 0]) if mode == "move" else dict(attributes={"ID": "REV-" + key[3:]})
            payload["updates"].append(dict(handle=r["handle"], etag=r["etag"], set=patch))

    def once(_):
        net.state()
        net.exchanges.clear()
        times = {}
        start = clock()
        if mode != "read":
            method = "create_entities_batch" if mode == "insert" else "update_entities_batch"
            rid, receipt, times = net.write(method, payload, N)
        reading = clock()
        current = data(blocks())
        end = clock()
        calls = net.exchanges.copy()
        fp = fingerprint(current, target, handles=mode != "insert")
        if mode == "read":
            require(fp == source["full"] and net.state()["dbmod"] == source["dbmod"], "Read baseline mismatch")
        else:
            changed = {h for h, r in current.items() if before.get(h) != r}
            require(changed == set(receipt["handles"]) and len(changed) == N
                    and net.d.entities(types=["Line"]) == [source["seed"]], "Incorrect write scope")
            for h, (name, layer, xyz, attrs) in before.items():
                after = current[h]
                values = tuple((key, "REV-"+value[3:] if mode == "attributes" and key == "ID" else value)
                               for key, value, _ in attrs)
                require(tuple((k, v) for k, v, _ in after[3]) == values, "Attribute ownership mismatch")
                shift = (7, 11, 0) if mode == "move" else (0, 0, 0)
                require(after[2] == tuple(a+b for a, b in zip(xyz, shift)), "Wrong insertion point")
            undo = clock()
            result = net.cad.call("undo", target=net.target, referenceId=rid)
            times.update(undo_s=clock()-undo)
            net.d = net.d.refreshed()
            require(result["undone"] and result["verified"] and blocks() == original, "U failed")
            untouched(source["seed"])
        return dict(**fp, **times, elapsed_s=end-start, read_s=end-reading, wire_calls=len(calls),
                    host_ms=net.host_ms(calls), regen_s=None, export_s=None,
                    sent=sum(x["sent"] for x in calls), received=sum(x["received"] for x in calls), exchanges=calls)

    t.measure(once)


if __name__ == "__main__":
    t = trial("net")
    with Client.connect(pid=t.args.pid, session_id=t.args.session, timeout=180) as cad:
        run(t, Net(t, cad))
