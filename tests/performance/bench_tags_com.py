"""Read-only tagged block comparison. No mutations, commands or automatic fallback."""

from pathlib import Path
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent))
from bench_common import clock, fingerprint, require
from bench_com import single_host, raw_items, get_raw
from bench_tags import expected, trial, N


def run(t):
    baseline = t.load()
    single_host(t.args.pid)
    import win32process
    from win32com.client import GetActiveObject

    app = GetActiveObject("Gcad.Application.26")

    def state():
        require(win32process.GetWindowThreadProcessId(int(app.HWND))[1] == t.args.pid and app.Documents.Count == 1,
                "Unexpected process or document count")
        doc = app.ActiveDocument
        require(Path(doc.FullName) == t.path and not doc.ReadOnly and doc.GetVariable("CMDACTIVE") == 0
                and doc.GetVariable("TILEMODE") == 1 and doc.GetVariable("DWGTITLED") == 1
                and doc.GetVariable("DBMOD") == baseline["dbmod"] and doc.GetVariable("INSUNITS") == 4
                and doc.ModelSpace.Count == N+1, "Not the tagged baseline")
        source = doc.HandleToObject(baseline["seed"]["handle"])
        require(source.ObjectName == "AcDbLine" and source.Layer == t.layer and tuple(source.StartPoint) == (0, 0, 0)
                and tuple(source.EndPoint) == (40, 0, 0) and source.OwnerID == doc.ModelSpace.ObjectID,
                "Seed mismatch")
        return doc.ModelSpace

    target = expected(t.layer, "read")
    def once(_):
        single_host(t.args.pid)
        model = state()
        start = clock()
        result = {}
        for obj in raw_items(model):
            h = get_raw(obj, "Handle").upper()
            if h == baseline["seed"]["handle"]:
                continue
            require(h not in result and get_raw(obj, "ObjectName") == "AcDbBlockReference", "Unexpected model entry")
            attrs = tuple(sorted((get_raw(a, "TagString", "att"), get_raw(a, "TextString", "att"),
                                  tuple(get_raw(a, "InsertionPoint", "att"))) for a in
                                 obj.Invoke(obj.GetIDsOfNames("GetAttributes"), 0, 1, True)))
            result[h] = (get_raw(obj, "Name"), get_raw(obj, "Layer"), tuple(get_raw(obj, "InsertionPoint")), attrs)
        elapsed = clock() - start
        fp = fingerprint(result, target, handles=True)
        require(fp == baseline["full"], "Changed handles, block names, positions or attributes")
        state()
        return dict(**fp, elapsed_s=elapsed, read_s=elapsed, wire_calls=None, sent=None, received=None,
                    property_reads=N*11+1)

    t.measure(once)


if __name__ == "__main__":
    run(trial("com"))
