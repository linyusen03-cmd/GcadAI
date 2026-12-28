"""One local M2.1 Lab operation. No CAD launch, plugins, COM or nonstandard modules."""
import argparse
import hashlib
import hmac
import json
import os
from pathlib import Path
import re
import secrets
import time


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("run")
    parser.add_argument("action", choices=("status", "fixture", "fixtureannotated", "open", "activate", "close", "audit", "register",
                                         "reviewclose", "discardreviewed", "registersave", "apiprobe",
                                         "fixturetables", "audittables", "vectoraudit", "dimprobecreate", "dimprobebind", "dimprobenear",
                                         "dimprobestart", "dimprobeend", "dimprobeunbind", "dimprobestatus",
                                         "dimprobeaudit", "dimproberepaired",
                                         "dimcontrol", "dimregister", "dimattach", "dimcheck",
                                         "dimcopynear", "dimcopystart", "dimcopyend",
                                         "wmfselection", "wmfmodel", "wmfstatus",
                                         "wmfarm", "wmfrestore", "wmffont",
                                         "fixtureviewports", "fixtureplotmodel", "fixtureunlocked", "auditviewports", "viewportsignals",
                                         "testlock", "lockstatus", "framedrift",
                                         "fixturestandards", "fixturelayout", "fixturebounds", "auditstandards", "auditlayout",
                                         "openreadonly", "inspectselection", "pickfirst", "clearfirst", "abort",
                                         "externaladd", "externaledit", "externalundo", "externalredo", "externalstatus",
                                         "externalerase", "externalrestore", "externalreerase"))
    parser.add_argument("alias", nargs="?")
    args = parser.parse_args()
    if os.name != "nt" or not re.fullmatch(r"[a-zA-Z0-9_-]{1,64}", args.run):
        parser.error("Expected a Windows sandbox/m2 run name")
    root = Path(__file__).resolve().parents[2] / "sandbox" / "m2" / args.run
    lab = root / "lab"
    if lab.resolve(strict=True) != lab:
        parser.error("Unexpected directory")
    config = json.loads((lab / "lab.json").read_text(encoding="utf-8-sig"))
    ready = json.loads((lab / "ready.json").read_text(encoding="utf-8"))
    if ready != {k: config[k] for k in ("pid", "startTicks")}:
        parser.error("Unexpected process")
    if args.action == "status":
        if args.alias:
            parser.error("status takes no target")
    elif args.alias not in config["drawings"]:
        parser.error("Expected a configured drawing alias")
    elif args.action == "audit" and args.alias not in ("E", "F"):
        parser.error("Audit is limited to E and F")
    elif args.action == "fixtureannotated" and args.alias != "E":
        parser.error("Annotated fixture is limited to E")
    elif args.action in ("fixturestandards", "fixturebounds", "auditstandards") and args.alias != "B":
        parser.error("Standards fixture is limited to B")
    elif args.action in ("fixturelayout", "auditlayout") and args.alias != "C":
        parser.error("Layout fixture is limited to C")
    elif args.action == "close" and args.alias in ("E", "F"):
        parser.error("Automatic close is disabled for E and F")
    elif args.action == "register" and args.alias != "G":
        parser.error("Registration is limited to G")
    elif args.action == "registersave" and args.alias != "D":
        parser.error("In-place validation is limited to D")
    elif args.action == "openreadonly" and args.alias != "B":
        parser.error("Read-only opening is limited to B")
    elif args.action.startswith("external") and args.alias != "A":
        parser.error("External command exercise is restricted to A")
    elif args.action in ("inspectselection", "pickfirst", "clearfirst", "abort") and args.alias != "A":
        parser.error("Selection and rollback probes are limited to A")
    if args.action == "dimcontrol" and args.alias != "A":
        parser.error("Only A may receive the control dimension")
    if args.action in ("dimregister", "dimattach", "dimcopynear", "dimcopystart", "dimcopyend") and args.alias != "G":
        parser.error("D05 copy action requires G")
    if args.action == "dimcheck" and args.alias not in ("A", "G"):
        parser.error("D05 check requires A or G")
    if args.alias == "G":
        if args.action not in ("register", "open", "activate", "close", "reviewclose", "discardreviewed",
                               "dimregister", "dimattach", "dimcheck", "dimcopynear", "dimcopystart", "dimcopyend"):
            parser.error("G must be created separately by the authorized export")
        for item in (lab / "export.local", root / "G/同名测试.dwg", root / "G/同名测试.dwg.sha256"):
            if not item.is_file() or item.resolve(strict=True) != item or item.stat().st_nlink != 1:
                parser.error("Missing or redirected G file")
    for relative in config["drawings"].values():
        drawing = root / relative
        if drawing.exists() and drawing.stat().st_nlink != 1:
            parser.error("Hard-linked drawing")

    seq = 1
    while (lab / f"{seq}.req").exists():
        if not (lab / f"{seq}.json").is_file():
            parser.error(f"Unresolved request {seq}. Inspect it before continuing")
        seq += 1
    response = lab / f"{seq}.json"
    if response.exists():
        parser.error("Unexpected previous receipt")
    body = f"{seq} {time.time_ns() // 1_000_000} {args.action} {args.alias or '-'}".encode("ascii")
    signature = hmac.new(bytes.fromhex(config["token"]), body, hashlib.sha256).hexdigest()
    temp = lab / (secrets.token_hex(16) + ".pending")
    with temp.open("xb") as stream:
        stream.write(body + b" " + signature.encode("ascii"))
    temp.rename(lab / f"{seq}.req")  # On Windows rename refuses an existing destination.
    deadline = time.monotonic() + (60 if args.alias in ("E", "F") else 15)
    while time.monotonic() < deadline:
        try:
            reply = json.loads(response.read_text(encoding="utf-8"))
        except (FileNotFoundError, PermissionError):
            time.sleep(0.1)
            continue
        if reply.get("id") != seq:
            parser.error("Wrong receipt")
        print(json.dumps(reply, ensure_ascii=False))
        return 0 if reply.get("ok") else 1
    parser.error(f"Request {seq}: outcome unknown. Inspect {response} before proceeding")


if __name__ == "__main__":
    raise SystemExit(main())
