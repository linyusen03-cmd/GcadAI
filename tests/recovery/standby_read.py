"""Explicitly requested read-only standby. No primary client, loader or document commands."""
import ctypes as ct
from ctypes import wintypes as wt
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from trial_guard import Trial, log, parser, require


def inspect(trial, expected):
    from win32com.client import GetActiveObject

    app = GetActiveObject("Gcad.Application.26")
    window_pid = ct.WinDLL("user32", use_last_error=True).GetWindowThreadProcessId
    window_pid.argtypes = [wt.HWND, ct.POINTER(wt.DWORD)]
    window_pid.restype = wt.DWORD

    def identity():
        pid = wt.DWORD()
        require(window_pid(int(app.HWND), ct.byref(pid)) and pid.value == trial.args.pid,
                "Active automation object is not the requested Lab PID. No document inspected.")
        trial.verify()

    identity()
    doc = app.ActiveDocument
    require(Path(doc.FullName) == trial.path and Path(doc.FullName).is_absolute(), "Not the registered drawing")
    require(app.Documents.Count in ((1,) if trial.args.alias == "A" else (1, 2)), "Unexpected document count")
    opened = {Path(item.FullName) for item in app.Documents}
    require(trial.path in opened and opened <= {trial.path, trial.other}, "Foreign document")

    def state():
        identity()
        require(Path(app.ActiveDocument.FullName) == trial.path and Path(doc.FullName) == trial.path,
                "Active drawing changed")
        values = {k: doc.GetVariable(k) for k in ("CMDACTIVE", "CMDNAMES", "DBMOD", "DWGTITLED",
                                                  "TILEMODE", "INSUNITS", "CTAB", "CLAYER")}
        require(not doc.ReadOnly and values["CMDACTIVE"] == 0 and values["CMDNAMES"] == ""
                and bool(values["DWGTITLED"]) and bool(values["TILEMODE"]) and values["INSUNITS"] == 4
                and values["CLAYER"] == "0" and values["DBMOD"] == expected["dbmod"], "Unexpected CAD state")
        return dict(variables=values, readOnly=bool(doc.ReadOnly), modelCount=doc.ModelSpace.Count,
                    layerCount=doc.Layers.Count, currentLayer=doc.ActiveLayer.Name,
                    layerHandle=str(doc.ActiveLayer.Handle).upper(),
                    opened=sorted(map(str, opened)))

    before = state()
    require(before["currentLayer"] == "0" and before["layerCount"] >= 1
            and re.fullmatch("[1-9A-F][0-9A-F]*", before["layerHandle"]), "Cannot verify current layer")
    rows = expected["rows"]
    require(len(rows) == before["modelCount"] <= 1, "Model scope mismatch")
    found = []
    for item in doc.ModelSpace:
        require(len(found) == 0 and item.ObjectName == "AcDbLine", "Unexpected model object")
        row = dict(handle=str(item.Handle).upper(), layer=item.Layer, start=list(item.StartPoint), end=list(item.EndPoint))
        require(row == rows[0] and re.fullmatch("[1-9A-F][0-9A-F]*", row["handle"]), "Wrong marker or handle")
        found.append(row)
    require(found == rows and state() == before, "Drawing changed during standby inspection")
    return dict(before, rows=found, dbmod=before["variables"]["DBMOD"])


def main():
    p = parser()
    p.add_argument("--explicit-read-only", required=True, action="store_true")
    args = p.parse_args()
    require(sys.flags.isolated and sys.dont_write_bytecode, "Use -I -B in a separate standby process")
    trial = Trial(args)
    trigger = trial.load("triggered")
    require(not trial.marker("inspected").exists() and not trial.marker("recovered").exists(), "Already inspected")
    if args.case != "offline":
        trial.require_registration()
    request_id = uuid4().hex
    with trial.journal("standby") as stream:
        log(stream, "explicit_read_only", dict(trial.identity, channel="COM", requestId=request_id,
            reason=trigger["reason"], original=trigger.get("referenceId"), sessionId=trigger.get("sessionId"),
            target=trigger.get("target"), saved=False, committed=False))
        try:
            observed = inspect(trial, trigger)
        except Exception as error:
            log(stream, "refused", {"type": type(error).__name__, "hresult": getattr(error, "hresult", None)})
            raise
        trial.save("inspected", channel="COM", requestId=request_id, original=trigger.get("referenceId"),
                   reason=trigger["reason"], observed=observed, committed=False, saved=False)
        log(stream, "pass", observed)
        print("PASS explicit read-only inspection", request_id)


if __name__ == "__main__":
    main()
