"""O04. Dedicated dual-layout Lab C. Verify plotting, one-time approval, and exact restoration."""

import argparse
from hashlib import sha256
from pathlib import Path
import re
import sys
from uuid import uuid4

sys.path.insert(0, str(Path(__file__).resolve().parent))
from viewports3 import ROOT, WINDOWS, exercise, require


def plot_check(args, path, bind, state, audit, pages, before, record, error):
    ops = bind()
    initial = state()
    catalog = ops.read("plot_catalog")["result"]
    record("device", catalog)
    device = catalog["device"]
    require(device.lower() == "dwg to pdf.pc3" and "A3" in catalog["media"]
            and "monochrome.ctb" in catalog["styles"] and catalog["color_dependent"], "Unknown PDF device")
    destination = path.parent.parent / f"plot-{args.case}-{uuid4().hex}.pdf"

    def page(key):
        code = "M3-01" if key else "M3-02"
        layout = pages[key]
        x, w, h = WINDOWS[code]
        paper = args.case != "model"
        row = dict(code=code, media="A3", layout=layout["name"] if paper else "Model",
                   orientation="landscape" if key else "portrait", style="color" if key else "monochrome.ctb",
                   scale=2 if args.case == "scale" else "fit")
        if args.case != "layout":
            if paper:
                x = 0
            if key:
                group = layout if paper else before["model"]
                frame, = [o["handle"] for o in group["objects"] if o["shape"].get("closed")
                          and o["shape"]["vertices"][0] == [x, 0, 0]]
                row["frame"] = frame
            else:
                row["window"] = [x, 0, x+w, h]
        return row

    sheets = [page(True), page(False)]
    if args.case == "single":
        sheets = sheets[:1]
    payload = dict(destination=str(destination), device=device, sheets=sheets)

    def negative(code, **override):
        try:
            ops.validate("plot_pdf", dict(payload, **override))
        except error as exc:
            require(exc.response["code"] == code and exc.response["committed"] is False, str(exc))
        else:
            raise RuntimeError("Unsafe setup allowed")
        require(state() == initial and not destination.exists(), "Negative case had side effects")

    negative("NO_DEVICE", device="GcadAI-missing.pc3")
    negative("BAD_MEDIA", sheets=[dict(sheets[0], media="missing-media")])
    negative("NO_PLOT_STYLE", sheets=[dict(sheets[0], style="missing.ctb")])
    negative("DUPLICATE_SHEET", sheets=[sheets[0], sheets[0]])
    negative("SHEET_NUMBER", sheets=[dict(sheets[0], code="NO-TITLE")])
    negative("SHEET_NUMBER", sheets=[dict(sheets[0], title_handle="F")])
    negative("BAD_WINDOW", sheets=[dict(sheets[-1], window=[5, 5, 1, 1])])
    other = pages[True]["name"] if args.case == "model" else "Model"
    negative("WRONG_PLOT_SPACE", sheets=[dict(sheets[0], layout=other)])
    plan = ops.validate("plot_pdf", payload)
    preview = plan["preview"]
    require(plan["approvalRequired"] and preview["dry_run"] and not preview["committed"]
            and preview["affected_count"] == len(sheets) and preview["destination"] == str(destination)
            and not destination.exists() and not Path(preview["pending"]).exists()
            and state() == initial and audit() == before, "Preflight changed state or output")
    approval = dict(decision="approve_once", method="plot_pdf", validationId=plan["validationId"],
                    expectedPath=str(path), previewDigest=plan["previewDigest"])
    try:
        ops.apply(plan["validationId"])
    except ValueError:
        pass
    else:
        raise RuntimeError("Client allowed unapproved plot")
    ref = uuid4().hex

    def check(reply):
        record("receipt", reply)
        receipt = reply["data"]["receipt"]
        require(reply["ok"] and reply["committed"] and reply["saved"] and reply["data"]["verified"]
                and receipt["source"] == str(path) and not receipt["source_saved"] and receipt["disk_verified"]
                and receipt["destination"] == str(destination) and receipt["pages"] == len(sheets)
                and receipt["settings_preserved"] and not Path(preview["pending"]).exists()
                and receipt["dbmod_before"] == receipt["dbmod_after"] == initial["dbmod"]
                and receipt["sha256"] == sha256(destination.read_bytes()).hexdigest().upper(), "File receipt mismatch")
        require(audit() == before, "Layout or print setup changed during output")

    reply = ops.apply(plan["validationId"], request_id=ref, verify=check, approval=approval)
    require(reply["ok"] and not reply.get("replayed"), "Check print status by original ID")
    final = state()
    record("after", final)
    # A plot touches transient records. This invalidates prior plans even though
    # the native before/after audits above and the file hash are unchanged.
    require(final["revision"] >= initial["revision"] and dict(final, revision=initial["revision"]) == initial
            and bind().read("plot_catalog")["result"] == catalog, "State changed after print")
    record("pass", dict(sha256=reply["data"]["receipt"]["sha256"], path=str(destination), orders=sheets))
    print(destination)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--run", required=True)
    parser.add_argument("--pid", type=int, required=True)
    parser.add_argument("--session", required=True)
    parser.add_argument("--case", choices=["paper", "model", "layout", "scale", "single"], default="paper")
    args = parser.parse_args()
    require(re.fullmatch(r"m3[A-Za-z0-9_-]{1,62}", args.run), "Dedicated M3 trial required")
    output = ROOT / "reports/runs" / f"pdf3-{args.run}-{args.case}-{uuid4().hex}.jsonl"
    print(output, flush=True)
    with output.open("x", encoding="utf-8") as f:
        exercise(args, f, plot_check)
    print("PASS O04 files. Verify rendered content separately.")
