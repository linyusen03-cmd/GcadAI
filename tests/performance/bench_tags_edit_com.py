"""Explicit COM control worker. Only the verified M36_TAGGED benchmark in one disposable A.

No flag performs a read-only preflight. --allow-roundtrip permits this fixed
edit and its inverse, one warmup plus three measured rounds. Never saves.
"""

import argparse
from pathlib import Path
import re
import sys

ROOT = next(p for p in Path(__file__).resolve().parents if (p / "GcadAI.sln").is_file())
sys.path.insert(0, str(ROOT / "tests/performance"))
from bench_common import Trial, clock, fingerprint, require
from bench_tags import N, NAME, expected


def targets(original, layer, mode):
    # Map by exact source row, never by enumeration order or a proximity search.
    before = expected(layer, "initial")
    after = expected(layer, mode)
    pairs = dict(zip(before, after, strict=True))
    require(mode in ("attributes", "move") and len(pairs) == len(original) == N == 1000
            and set(original.values()) == pairs.keys(), "Not the exact synthetic source")
    return {h: pairs[row] for h, row in original.items()}


def changed_only(current, before, after, permitted):
    require(before.keys() == current.keys() == after.keys(), "Handle set changed")
    changed = [h for h, row in current.items() if row != before[h]]
    require(all(h in permitted and current[h] == after[h] for h in changed),
            "Unknown modification; no automatic restoration")
    return changed


def run(t):
    from bench_com import single_host, raw_items, get_raw
    source = t.load()
    args = t.args
    single_host(args.pid)
    t.verify()
    import pythoncom
    import win32process
    from win32com.client import GetActiveObject, VARIANT

    app = GetActiveObject("Gcad.Application.26")
    def active():
        require(win32process.GetWindowThreadProcessId(int(app.HWND))[1] == args.pid and app.Documents.Count == 1,
                "Not the approved single host")
        doc = app.ActiveDocument
        require(Path(doc.FullName) == t.path and not doc.ReadOnly and doc.GetVariable("CMDACTIVE") == 0
                and doc.GetVariable("DWGTITLED") == 1 and doc.GetVariable("TILEMODE") == 1
                and doc.GetVariable("INSUNITS") == 4 and doc.GetVariable("DBMOD") == source["dbmod"]
                and doc.ModelSpace.Count == N+1, "Document, units, count or DBMOD changed")
        return doc

    doc = active()
    owner = doc.ModelSpace.ObjectID
    layer_handle = doc.Layers.Item(t.layer).Handle
    definition = doc.Blocks.Item(NAME).Handle
    seed = source["seed"]
    require(source["dbmod"] & 1 and seed["layer"] == t.layer and seed["type"] == "Line"
            and seed["start"] == [0, 0, 0] and seed["end"] == [40, 0, 0], "Missing initialization record")

    def guard():
        current = active()
        layer, block = current.Layers.Item(t.layer), current.Blocks.Item(NAME)
        require(current.ModelSpace.ObjectID == owner and layer.Handle == layer_handle and layer.Name == t.layer
                and layer.LayerOn and not layer.Lock and not layer.Freeze and layer.Color == 4
                and block.Handle == definition and block.Name == NAME and block.Count == 3
                and tuple(block.Origin) == (0, 0, 0), "Layer or definition no longer matches")
        sample = current.HandleToObject(seed["handle"])
        require(str(sample.Handle).upper() == seed["handle"] and sample.OwnerID == owner and sample.Layer == t.layer
                and sample.ObjectName == "AcDbLine" and tuple(sample.StartPoint) == (0, 0, 0)
                and tuple(sample.EndPoint) == (40, 0, 0), "Seed changed")
        return current.ModelSpace

    ids = {}
    def dispid(obj, name):
        if name not in ids:
            ids[name] = obj.GetIDsOfNames(name)
        return ids[name]

    def get_attributes(obj):
        raw = obj.Invoke(dispid(obj, "GetAttributes"), 0, pythoncom.DISPATCH_METHOD, 1)
        require(raw is not None and len(raw) == 2, "Expected two native attributes")
        return [getattr(a, "_oleobj_", a) for a in raw]

    def attr(obj, field):
        # InsertionPoint is defined by distinct dispatch interfaces.
        return get_raw(obj, field, "attribute")

    def snapshot():
        rows, mapping, refs = {}, {}, {}
        skipped = 0
        # raw_items creates a fresh enumerator on EVERY scan.
        for block in raw_items(guard()):
            h = str(get_raw(block, "Handle")).upper()
            if h == seed["handle"]:
                skipped += 1
                continue
            require(h not in rows and get_raw(block, "ObjectName") == "AcDbBlockReference"
                    and get_raw(block, "OwnerID") == owner and get_raw(block, "Name") == NAME
                    and get_raw(block, "Layer") == t.layer, "Unexpected model object")
            values, children = {}, {}
            for attribute in get_attributes(block):
                tag = attr(attribute, "TagString")
                require(tag in ("ID", "KEEP") and tag not in children and attr(attribute, "Layer") == t.layer,
                        "Wrong attribute tag or layer")
                children[tag] = attribute
                values[tag] = (attr(attribute, "TextString"), tuple(attr(attribute, "InsertionPoint")))
            rows[h] = (NAME, t.layer, tuple(get_raw(block, "InsertionPoint")),
                       tuple((k, *values[k]) for k in ("ID", "KEEP")))
            mapping[h] = tuple(str(attr(children[k], "Handle")).upper() for k in ("ID", "KEEP"))
            refs[h] = (block, children["ID"])
        require(skipped == 1 and len(rows) == N and len({v for pair in mapping.values() for v in pair}) == 2*N,
                "Incomplete scan or reused attribute handle")
        return rows, mapping, refs

    original, children, _ = snapshot()
    require(fingerprint(original, expected(t.layer, "initial"), handles=True) == source["full"],
            "Not the registered 1000-block model")
    desired = targets(original, t.layer, args.case)
    target_values = expected(t.layer, args.case)
    t.log("verified_source", dict(definition=definition, layer=layer_handle, seed=seed["handle"],
                                  model_count=N+1, children=children, original=original))
    if not args.allow_roundtrip:
        print("Read-only baseline verified. No changes made.", flush=True)
        return

    def vec(xyz):
        return VARIANT(pythoncom.VT_ARRAY | pythoncom.VT_R8, tuple(xyz))

    zero = vec((0., 0., 0.))
    forward, backward = vec((7., 11., 0.)), vec((-7., -11., 0.))

    def change(h, reference, reverse):
        block, attribute = reference
        previous, new = (desired[h], original[h]) if reverse else (original[h], desired[h])
        require(str(get_raw(block, "Handle")).upper() == h and get_raw(block, "Layer") == t.layer
                and tuple(get_raw(block, "InsertionPoint")) == previous[2], "Reference changed before edit")
        if args.case == "attributes":
            require(str(attr(attribute, "Handle")).upper() == children[h][0]
                    and attr(attribute, "TagString") == "ID" and attr(attribute, "TextString") == previous[3][0][1],
                    "Unexpected original ID")
            attribute.Invoke(dispid(attribute, "TextString"), 0, pythoncom.DISPATCH_PROPERTYPUT, 0, new[3][0][1])
        else:
            block.Invoke(dispid(block, "Move"), 0, pythoncom.DISPATCH_METHOD, 0, zero, backward if reverse else forward)

    def restore(attempted):
        # Do not replay a failed call. Re-enumerate and restore only verified
        # differences whose exact before and after images are both known.
        single_host(args.pid)
        t.verify()
        current, attr_handles, refs = snapshot()
        require(attr_handles == children, "Attribute ownership changed")
        changed = changed_only(current, original, desired, attempted)
        t.log("restore_plan", dict(count=len(changed), handles=changed))
        for i, h in enumerate(changed):
            if i % 100 == 0:
                guard()
            change(h, refs[h], True)
        restored, mapping, _ = snapshot()
        require(restored == original and mapping == children and
                fingerprint(restored, expected(t.layer, "initial"), handles=True) == source["full"],
                "Restoration failed. Do not retry")
        guard()
        t.verify()
        t.log("restored", dict(count=len(changed), fingerprint=source["full"], method="verified_inverse"))

    def once(_):
        single_host(args.pid)
        t.verify()
        baseline, attr_handles, refs = snapshot()
        require(baseline == original and attr_handles == children, "Not the original fixture")
        attempted = set()
        start = clock()
        try:
            for i, (h, ref) in enumerate(refs.items()):
                if i % 100 == 0:
                    guard()
                attempted.add(h)
                change(h, ref, False)
            written = clock()
            current, mapping, _ = snapshot()
            end = clock()
            require(current == desired and mapping == children, "Unexpected state or block ownership")
            fp = fingerprint(current, target_values, handles=True)
            t.log("verified_write", fp)
        except Exception as exc:
            t.log("interrupted", dict(message=str(exc), attempted=len(attempted)))
            restore(attempted)
            raise
        cleanup = clock()
        restore(attempted)
        return dict(**fp, elapsed_s=end-start, apply_s=written-start, read_s=end-written, cleanup_s=clock()-cleanup,
                    cleanup_kind="verified_inverse", restored=True, wire_calls=None, host_ms=None,
                    sent=None, received=None, regen_s=None, export_s=None)

    t.measure(once)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", required=True, type=int)
    parser.add_argument("--session", required=True)
    parser.add_argument("--case", choices=["attributes", "move"], required=True)
    parser.add_argument("--allow-roundtrip", action="store_true", help="Authorize only this fixed edit and restoration")
    args = parser.parse_args()
    require(sys.flags.isolated and sys.flags.dont_write_bytecode and sys.maxsize > 2**32
            and re.fullmatch("m3[A-Za-z0-9_-]{1,46}", args.run) and re.fullmatch("[0-9a-fA-F]{32}", args.session)
            and 0 < args.pid < 2**31 and N == 1000 and NAME == "M36_TAGGED", "Explicit isolated Lab run required")
    args.size, args.alias, args.scope = N, "A", "full"
    run(Trial("com", args))
