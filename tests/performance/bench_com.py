"""Independent control worker. x64 Python -I -B. No discovery fallback, commands or file operations in CAD."""

import ctypes as ct
import os
from pathlib import Path
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_common import WINDOW, Trial, clock, expected, fingerprint, grid, options, require, specs


def single_host(pid):
    import psutil
    session_id = ct.WinDLL("kernel32", use_last_error=True).ProcessIdToSessionId

    def session(p):
        out = ct.c_uint()
        require(session_id(p, ct.byref(out)), "Unknown login session")
        return out.value

    caller = session(os.getpid())
    matches = [p for p in psutil.process_iter(["pid", "name"]) if (p.info["name"] or "").lower() == "gcad.exe"
               and session(p.pid) == caller]
    require(len(matches) == 1 and matches[0].pid == pid and matches[0].username() == psutil.Process().username(),
            "The selected Lab must be the only GstarCAD in this user session")


def raw_items(collection):
    """Request a new cursor each time. A cursor cached by pywin32 is exhausted after the first pass."""
    import pythoncom
    source = getattr(collection, "_oleobj_", collection)
    enum = source.InvokeTypes(pythoncom.DISPID_NEWENUM, 0, 2, (pythoncom.VT_UNKNOWN, 0), ())
    iterator = enum.QueryInterface(pythoncom.IID_IEnumVARIANT)
    iterator.Reset()
    while True:
        batch = iterator.Next(128)
        if not batch:
            break
        yield from batch


_ids = {}


def get_raw(dispatch, name, group="entity"):
    key = (group, name)
    if key not in _ids:
        _ids[key] = dispatch.GetIDsOfNames(name)
    return dispatch.Invoke(_ids[key], 0, 2, True)


def run(t):
    args = t.args
    baseline = t.load()
    single_host(args.pid)
    import pythoncom
    import win32process
    from win32com.client import GetActiveObject, VARIANT

    def vector(xyz):
        return VARIANT(pythoncom.VT_ARRAY | pythoncom.VT_R8, tuple(xyz))

    app = GetActiveObject("Gcad.Application.26")

    def check_process():
        require(win32process.GetWindowThreadProcessId(int(app.HWND))[1] == args.pid, "Wrong COM instance")

    check_process()
    t.verify()
    doc = app.ActiveDocument
    require(Path(doc.FullName) == t.path, "Wrong registered fixture")
    model = doc.ModelSpace
    owner = model.ObjectID
    writing = args.case == "lines"
    layer = t.layer
    n = args.size
    rows_expected = {"lines": expected(n, layer)} if writing else {m: list(grid(n, args.alias, m)) for m in ("full", "window")}
    payload = list(specs(n, layer)) if writing else []
    allowed = {t.path, t.base / "A/同名测试.dwg"}

    def state(count, *, initial=False):
        check_process()
        active = app.ActiveDocument
        require(Path(active.FullName) == Path(doc.FullName) == t.path and active.ModelSpace.ObjectID == owner
                and not doc.ReadOnly and int(doc.GetVariable("CMDACTIVE")) == 0 and doc.GetVariable("TILEMODE") == 1
                and doc.GetVariable("DWGTITLED") == 1 and doc.GetVariable("INSUNITS") == (4 if args.alias == "A" else 6)
                and model.Count == count, "Unexpected document, units, command or object count")
        mod = int(doc.GetVariable("DBMOD"))
        require(mod == baseline["dbmod"] or (writing and not initial and mod == baseline["dbmod"] | 1),
                "Unexpected DBMOD")
        if writing:
            locked = doc.Layers.Item(layer)
            require(args.alias == "A" and args.allow_cleanup and app.Documents.Count == 1
                    and str(locked.Handle).upper() == baseline["layer"]["handle"] and locked.Name == layer
                    and not locked.Lock and not locked.Freeze and locked.LayerOn and locked.Color == 4,
                    "Missing or changed disposable marker layer")
        return mod

    require(all(Path(d.FullName) in allowed for d in app.Documents), "Foreign drawing")
    initial = state(0 if writing else n, initial=True)
    t.log("guard", dict(pid=args.pid, model=str(model.Handle), dbmod=initial, name=doc.Name, layer=layer))
    if not writing:
        sample = doc.HandleToObject(baseline["sample"])
        require(sample.OwnerID == owner and sample.Layer == "0" and sample.ObjectName == "AcDbLine"
                and str(sample.Handle).upper() == baseline["sample"], "Not the expected grid")
    selection = None
    if not writing and args.scope != "full":
        # Use a private in-memory set. Never touch pickfirst, existing sets or their objects.
        selection = doc.SelectionSets.Add("M36_" + uuid4().hex[:16])

    def inspect(collection):
        rows = {}
        reads = 0
        for item in raw_items(collection):
            name, h, current_layer = get_raw(item, "ObjectName"), str(get_raw(item, "Handle")).upper(), get_raw(item, "Layer")
            reads += 3
            require(h not in rows, "Repeated handle")
            if name == "AcDbLine":
                value = ("Line", current_layer, tuple(get_raw(item, "StartPoint")), tuple(get_raw(item, "EndPoint")))
                reads += 2
            elif writing and name == "AcDbText":
                value = ("Text", current_layer, tuple(get_raw(item, "InsertionPoint")), get_raw(item, "Height"),
                         get_raw(item, "TextString"), get_raw(item, "StyleName"))
                reads += 4
            else:
                raise RuntimeError("Unexpected entity in controlled fixture")
            if writing:
                value = (*value, int(get_raw(item, "Color")), get_raw(item, "Linetype").lower(),
                         get_raw(item, "LinetypeScale"), int(get_raw(item, "Lineweight")))
                reads += 4
            rows[h] = value
        return rows, reads

    # Cache only stable type/member combinations. Avoid rebuilding a dynamic
    # pywin32 wrapper and looking up type information for every new object.
    def invoke(obj, group, member, flags, result, *values):
        key = (group, member)
        if key not in _ids:
            _ids[key] = obj.GetIDsOfNames(member)
        return obj.Invoke(_ids[key], 0, flags, result, *values)

    def once(mode):
        single_host(args.pid)
        t.verify()
        mod = state(0 if writing else n)
        created = {}
        timing = {}
        start = clock()
        if writing:
            for index, item in enumerate(payload):
                if index and index % 200 == 0:
                    state(index)
                if item["type"] == "Line":
                    obj = invoke(model._oleobj_, "space", "AddLine", 1, True, vector(item["start"]), vector(item["end"]))
                else:
                    obj = invoke(model._oleobj_, "space", "AddText", 1, True, item["text"], vector(item["position"]),
                                 float(item["height"]))
                    invoke(obj, "text", "StyleName", 4, False, item["text_style"])
                invoke(obj, "entity", "Layer", 4, False, layer)
                h = str(get_raw(obj, "Handle")).upper()
                require(h not in created, "Reused write handle")
                created[h] = obj
            timing["create_s"] = clock() - start
            state(2*n)
        read_start = clock()
        if mode == "window":
            selection.Clear()
            selection.Select(0, vector((*WINDOW[:2], 0)), vector((*WINDOW[2:], 0)))
            rows, reads = inspect(selection)
            # Native selection uses display tolerance. Refine actual endpoints
            # to the same world-coordinate containment used by the .NET worker.
            timing["selection_candidates"] = len(rows)
            rows = {h: row for h, row in rows.items() if all(
                WINDOW[0] <= p[0] <= WINDOW[2] and WINDOW[1] <= p[1] <= WINDOW[3] for p in row[2:4])}
        else:
            rows, reads = inspect(model)
        end = clock()
        if mode == "window":
            selection.Clear()
        result = fingerprint(rows, rows_expected[mode], handles=not writing)
        if not writing:
            require(result == baseline[mode] and state(n) == mod, "Different baseline, selection or DBMOD")
        else:
            # No cleanup on partial writes, uncertain provenance or failed independent readback.
            require(set(created) == set(rows) and len(created) == 2*n and all(v[1] == layer for v in rows.values()),
                    "Ownership or content mismatch; retain the model")
            t.log("verified_creation", dict(handles=list(created), digest=result["digest"], layer=layer))
            single_host(args.pid)
            t.verify()
            state(2*n)
            cleanup = clock()
            for i, (h, obj) in enumerate(created.items()):
                if i % 100 == 0:
                    state(2*n-i)
                require(str(get_raw(obj, "Handle")).upper() == h and get_raw(obj, "Layer") == layer
                        and get_raw(obj, "OwnerID") == owner and get_raw(obj, "ObjectName") == "AcDb" + rows[h][0],
                        "Object changed, stopping cleanup")
                invoke(obj, "entity", "Delete", 1, False)
            state(0)
            require(not inspect(model)[0], "Residual objects")
            timing.update(cleanup_s=clock()-cleanup, cleanup_kind="explicit_current_round_only", restored=True)
        return dict(**result, **timing, elapsed_s=end-start, read_s=end-read_start, host_ms=None, regen_s=None, export_s=None,
                    property_reads=reads, wire_calls=None, sent=None, received=None)

    t.measure(once)


if __name__ == "__main__":
    run(Trial("com", options("com")))
