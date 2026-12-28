"""Check the M3.6 release evidence, without attaching to CAD or loading any product assembly."""

import argparse
from collections import Counter
import csv
from hashlib import file_digest, sha256
from io import StringIO
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
PROOFS = ROOT / "reports/runs"
LABS = ROOT / "sandbox/m2"
MIGRATION = ROOT / "docs/migration"
CONFIG = ROOT / "docs/testing/m3-rc1.json"
CONFIGURATION = json.loads(CONFIG.read_text("utf-8"))
BINARY = CONFIGURATION["sha256"]
BUILD = CONFIGURATION["version"] + "+" + CONFIGURATION["source"]
EXTRA = CONFIGURATION["independent"]
G = {}
FILES = {}
RESULTS = {}
OUTPUTS = {}


def verify(ok, reason):
    if not ok:
        raise ValueError(reason)


def local(p):
    p = Path(p)
    verify(p.resolve(strict=True) == p and p.is_file() and p.is_relative_to(ROOT), f"Missing or redirected file {p}")
    return p.relative_to(ROOT).as_posix()


def track(path):
    key = local(path)
    if key not in FILES:
        with Path(path).open("rb") as f:
            FILES[key] = file_digest(f, "sha256").hexdigest().upper()
    return FILES[key]


def one(pattern, directory=PROOFS):
    files = list(directory.glob(pattern))
    verify(len(files) == 1, f"Expected one file matching {pattern}. Got {len(files)}")
    return files[0]


def load(path):
    track(path)
    return json.loads(path.read_text("utf-8-sig"))


def lines(path):
    track(path)
    with path.open(encoding="utf-8-sig") as f:
        for line in f:
            yield json.loads(line)


def evidence(path, last="pass"):
    # Hold only the terminal event in memory for large-volume tests.
    event = None
    for event in lines(path):
        verify(event["stage"] not in ("failed", "stop", "stopped"), f"Failure in {path.name}")
    verify(event and event["stage"] == last, f"Incomplete {path.name}")
    return event["data"]


def scan_csv(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def csv_text(records):
    stream = StringIO(newline="")
    writer = csv.DictWriter(stream, fieldnames=list(records[0]), lineterminator="\n")
    writer.writeheader()
    writer.writerows(records)
    return stream.getvalue()


def report(path, body):
    OUTPUTS[path] = body.encode("utf-8")


def verify_binary():
    cfg = CONFIGURATION
    kit = ROOT / "artifacts" / cfg["package"]
    manifest = load(kit / "manifest.json")
    delivery = ROOT / cfg["delivery"]
    verify(manifest["controlledWrite"] and manifest["singleFile"] and not manifest["labOnly"]
           and not manifest["autoSave"] and manifest["protocol"] == 2 and manifest["informationalVersion"] == BUILD
           and list(delivery.parent.iterdir()) == [delivery] and delivery.stat().st_size == 1091584
           and track(delivery) == track(kit / "GcadAI.Plugin.dll") == manifest["sha256"] == BINARY, "DLL mismatch")
    verify(track(ROOT / manifest["fixture"]) == manifest["fixtureSha256"], "Template changed")
    test = ROOT / manifest["offlineReport"]
    track(test)
    output = test.read_text("utf-8-sig")
    verify("C# offline: 90 passed, 0 failed" in output and "865/865" in output
           and "Ran 40 tests" in output and "Ran 9 tests" in output
           and all(f"PASS {n} " in output for n in (121, 42, 45)) and "Tracking offline: 25" in output
           and "FAIL " not in output, "Build or offline results are incomplete")
    verify(track(CONFIG) and track(MIGRATION / "workflows.csv"), "Source manifest")
    verify(track(ROOT / "artifacts/delivery/M2.6.0/GcadAI.Plugin.dll") ==
           "39E2CFE0C30F77A2B33151A54301E88E835A197A2C0B57C60F4DA34B2CD4116C", "Fallback changed")


def session(run, group="main"):
    base = LABS / run
    start = load(base / "start.json")
    ready = load(base / "lab/ready.json")
    verify(start["run"] == run and start["pid"] == ready["pid"] and start["start"] == str(ready["startTicks"])
           and start["version"] == BUILD and start["controlled"] and
           BINARY == start["sha"] == track(base / "lab/GcadAI.Plugin.dll")
           and start["labHash"] == track(base / "lab/GcadAI.Lab.dll"), "Fixture or binary mismatch " + run)
    final = load(base / "final.json")
    verify(final["ok"] and not final["result"]["opened"] and final["result"]["active"] is None, "Not closed " + run)
    closed = load(base / "closed.json")
    for record in closed if isinstance(closed, list) else [closed]:
        path = Path(record["path"])
        verify(path.is_relative_to(base) and track(path) == record["sha"], "Changed trial file " + run)
    client = base / "clients" / CONFIGURATION["client"]
    verify(track(client / "gcadai.exe") == "94CDAB659F325432146C6A7175639796559AEE32D4DB1400CC7F3DFD54EE6F6B",
           "Different embedded client " + run)
    journal = one(str(start["pid"]) + "-*.jsonl", client / "logs")
    events = lines(journal)
    head = next(events)
    info = head["detail"]
    verify(head["kind"] == "initialized" and head["channel"] == "dotnet" and info["processId"] == start["pid"]
           and info["version"] == BUILD and info["controlled"] and not info["testPaths"]
           and not info["inspectionOnly"] and Path(info["clientDirectory"]) == client, "Wrong edition " + run)
    counts = Counter()
    for event in events:
        verify(event["channel"] == "dotnet", "Mixed host channels " + run)
        if event["kind"] == "response":
            counts[event["detail"]["action"]] += 1
    verify(counts.get("status") and counts.get("documents"), "No document binding " + run)
    return dict(group=group, pid=start["pid"], session=info["sessionId"], version=BUILD, log=local(journal),
                actions=dict(counts), cases=[], files=[])


def check_primary(run, drivers):
    status = G[run] = session(run)
    client = LABS / run / "clients" / CONFIGURATION["client"]
    sdk = client / "src/gcadai-python"
    modules = {p.relative_to(sdk).as_posix(): track(p) for p in sdk.glob("*/*.py")}
    verify(modules and all(track(ROOT / "src/gcadai-python" / name) == value for name, value in modules.items()),
           "SDK version drift " + run)
    for path in sorted(PROOFS.glob(f"channel-{run}-*.json")):
        c = load(path)
        verify(c["run"] == run and c["ok"] and c["no_site"] and not c["rejected_imports"]
               and c["binary"] == BINARY and c["version"] == BUILD and c["mvid"] == CONFIGURATION["client"]
               and c["session"] == status["session"] and c["pid"] == status["pid"] and c["sdk"] == modules
               and "gcadai" in c["modules"], f"Invalid primary evidence {path.name}")
        status["files"].append(local(path))
        driver, argv = Path(c["driver"]).stem, c["args"]
        case = argv[0] if driver == "extra_p0" else ""
        for option in ("--case", "--format"):
            if option in argv:
                case = argv[argv.index(option)+1]
        status["cases"].append([driver, case])
    expected = [[d, c] for d in drivers for c in drivers[d]]
    verify(sorted(expected) == sorted(status["cases"]), "Missing or extra phases " + run)
    rules = {"tables3":"table", "dimension_more":"dimmore", "engineering3":"engineering3",
             "extra_p0":"extra-p0", "vector_export":"vector", "regression3":"p0"}
    for driver, case in expected:
        suffix = "-" + case if driver in ("extra_p0", "pdf3", "tables3", "regression3", "engineering3") else ""
        name = rules.get(driver, driver) + "-" + run + suffix + "-*.jsonl"
        if driver == "embedded_sample":
            name = EXTRA["ole"] + ".jsonl"
        source = one(name)
        terminal = evidence(source)
        if driver in ("extra_p0", "regression3", "blocks3"):
            verify(terminal["case"] == case, source.name)
        if driver == "extra_p0":
            verify(terminal.get("sha") == BINARY, source.name)
        if driver == "tables3":
            verify(terminal == case, source.name)
        if driver == "dimension_more":
            verify(terminal["mode"] == case and terminal["source_unchanged"], source.name)
        if driver == "vector_export":
            verify(terminal["format"] == case and terminal["scope"] == ["selection","model"], source.name)
        if driver == "pdf3":
            review = one(f"printed-{run}-{case}-*.json")
            proof = load(review)
            verify(proof["proof"] == source.name and len(proof["pages"]) == 2 and
                   track(ROOT / proof["file"]) == proof["sha256"] == terminal["sha256"], "Wrong PDF " + run)
            for page in proof["pages"]:
                track(ROOT / page["preview"])
            status["files"].append(local(review))
        status["files"].append(local(source))
        RESULTS[run, driver, case] = source
    for image in sorted((client / "sandbox/previews").glob("*.png")):
        track(image)
        status["files"].append(local(image))


def details():
    for name, doc in (("m3ha01", "pair_pass"), ("m3ha02", "restart_pass")):
        mode = doc.split("_")[0]
        source = one(f"h3-{mode}-{name}-*.jsonl")
        evidence(source, doc)
        G[name]["files"].append(local(source))
        if mode == "pair":
            G["m3hb01"]["files"].append(local(source))

    def matching(run, stage):
        return [line["data"] for line in lines(RESULTS[run]) if line["stage"] == stage]

    # Preserve each drawing's own source and handle, including repeated handles.
    match = ("m3rctab", "mdi3", "")
    common = []
    for key, x in (("B", 2000), ("C", 3000)):
        snapshots = matching(match, "marker."+key)
        verify(snapshots, "Missing cross-document row " + key)
        row = snapshots[0]["entities"][0]
        verify(all(item["entities"] == [row] for item in snapshots) and row["layer"] == "M2_"+key
               and row["start"] == [x,0,0] and row["end"] == [x,500,0], "Cross-document mix")
        common.append(row["handle"])
        data = dict(drawing=f"sandbox/m2/m3rctab/{key}/同名测试.dwg", handle=row["handle"], layer=row["layer"],
                    type=row["type"], x1=x, y1=0, z1=0, x2=x, y2=500, z2=0)
        report(PROOFS / f"m36-comparison-{key}.csv", "\ufeff" + csv_text([data]))
    verify(len(set(common)) == 1, "Same-handle test invalid")

    human = ("m3ha02", "extra_p0", "field")
    replies = matching(human, "response")
    verify([r["code"] for r in replies] == ["CANCELLED", "OUT_OF_RANGE", "TIMEOUT", "OK", "OK"]
           and replies[3]["data"]["value"] == [[100,100,0],[5100,100,0]] and replies[4]["data"]["value"] == 3000
           and matching(human, "readback")[0][-1]["measurement"] == 5000
           and matching(human, "undo")[0]["data"]["verified"], "Native input")
    for mode in ("selection", "cancel_selection"):
        raw = one(f"input-m3ha02-{mode}-*.jsonl")
        verify(evidence(raw) == mode, "Native selection")
        G["m3ha02"]["files"].append(local(raw))
    csv = RESULTS["m3ha02", "extra_p0", "vertices"].with_suffix(".csv")
    points = scan_csv(csv)
    verify([r["line"] for r in points] == list("111222") and [r["number"] for r in points] == list("123456"),
           "T07 CSV")
    track(csv)
    G["m3ha02"]["files"].append(local(csv))
    verify(len(matching(("m3drift01","extra_p0","drift"), "rejected_drift")) == 2, "J drift")
    verify(not matching(("m3rcobserve","extra_p0","observe"), "completed")[0]["mismatches"], "L changes")
    for alias in ("m3rcv1","m3rcv2"):
        receipt = matching((alias,"viewports3",""), "commit")[0]["data"]["receipt"]
        verify(receipt["lock_restored"] and receipt["dbmod_after"] & 5 and
               receipt["before"]["locked"] == (alias == "m3rcv1"), "O03 lock")
    for mode in ("selection", "model"):
        for ext, run in (("dxf","m3rcdxf"), ("wmf","m3rcwmf")):
            exported = LABS / run / f"O02-{mode}.{ext}"
            output = [d["data"]["receipt"] for d in matching((run, "vector_export", ext), "receipt")
                      if d["data"]["receipt"].get("destination") == str(exported)]
            verify(len(output) == 1 and output[0]["sha256"] == track(exported), f"{ext} content")
            if ext == "wmf":
                verify(output[0]["records"]["text_verified"], "WMF text")
                track(Path(str(exported) + ".png"))
        track(LABS / "m3rcblk" / ("B05-selection.dwg" if mode == "selection" else "B05-full.dwg"))
    windows = matching(("m3rcwmf","vector_export","wmf"), "lab.wmfrestore")
    verify(len(windows) == 2 and all(r["result"]["complete"] and r["result"]["filedia"] == 1 for r in windows),
           "FILEDIA")
    book = matching(("m3rcledger","engineering3","ledger"), "T05")[0]
    verify(track(Path(book["workbook"])) == book["sha256"].upper() ==
           matching(("m3rcledger","engineering3","ledger"), "unchanged_book")[0].upper(), "Workbook changed")
    sample = matching(("m3rcdxf","embedded_sample",""), "fixture")[0]
    verify(track(Path(sample["path"])) == sample["sha256"].upper(), "Embedded table changed")
    for run in ("m3rcpages","m3rcvis"):
        job = (run,"engineering3","pages")
        issue = matching(job,"T06")[0]["issues"][0]
        land = matching(job,"P09")[0]
        verify(issue["expected"] == 300 and issue["actual"] == 240 and land["total"] ==
               land["a"] + land["b"] - land["overlap"] == 734, "Engineering arithmetic")
    for run in ("m3rcsheet", "m3rcwork"):
        path = next(path for (key, _, _), path in RESULTS.items() if key == run).with_suffix(".csv")
        track(path)
        G[run]["files"].append(local(path))



def auxiliary():
    abort = EXTRA["fault"]
    special = load(ROOT / "artifacts" / CONFIGURATION["labOnly"] / "manifest.json")
    verify(special["informationalVersion"] == BUILD and special["labOnly"] and not special["controlledWrite"] and
           special["sha256"] != BINARY and special["sha256"] == track(LABS / abort / "lab/GcadAI.Plugin.dll"),
           "Lab-only failure injection was not isolated")
    lab = one(f"privileged-{abort}-erase-*.jsonl")
    evidence(lab)
    aborted = {item["stage"]: item["data"] for item in lines(lab)}
    verify(aborted["injected"]["code"] == "TEST_ABORT_AFTER_ERASE" and
           aborted["injected"]["committed"] is False and not aborted["rollback_changes"]["changes"]
           and not aborted["rollback_changes"]["sequence"], "Partial deletion")
    run = EXTRA["I"]
    inspection = session(run, "standby")
    cases = {}
    for mode in ("offline","missing","lost"):
        proof = [PROOFS / f"i3-{run}-{mode}-A-{phase}.json" for phase in ("triggered","inspected","recovered")]
        first, read, last = map(load, proof)
        verify(read["channel"] == "COM" and not read["committed"] and not read["saved"] and
               first["pid"] == read["pid"] and last["pid"] == inspection["pid"] and
               last["channel"] == "dotnet" and not last["pending"] and last["fresh"] != first.get("referenceId")
               and first["rows"] == read["observed"]["rows"] == last["rows"], "Standby mismatch " + mode)
        if mode == "lost":
            verify(first["referenceId"] == last["original"] == read["original"] and len(last["rows"]) == 1
                   and last["rows"][0]["end"] == [420,40,0], "Lost-response mismatch")
        if mode == "offline":
            verify(first["reason"] == "NO_V2_ENDPOINT" and first["pid"] != last["pid"], "Offline trigger")
        cases[mode] = [local(p) for p in proof]
    summary = one("bench-frame-summary-c0f301*.json")
    frame = load(summary)
    verify(frame["reset_verified"] and frame["successes"] == 3 and not frame["failures"]
           and frame["raster_stream_equal"], "Incomplete integrated task")
    for record in [frame["warmup"], *frame["rounds"]]:
        evidence(PROOFS / record)
        identity = next(r["data"] for r in lines(PROOFS / record) if r["stage"] == "binding")
        verify(identity["binary"] == BINARY, "Wrong frame DLL")
        session(identity["run"], "timing")
    return dict(injection=local(lab), recovery=cases, frame=local(summary))


def index(aux):
    migration = scan_csv(MIGRATION / "workflows.csv")
    plan = scan_csv(MIGRATION / "m3-workflows.csv")
    pending = {row["编号"]:row for row in plan}
    definitions = CONFIGURATION["workflows"]
    verify(len(migration) == len(definitions) == 52 and len(pending) == len(plan) == 22
           and {r["编号"] for r in migration} == set(definitions)
           and {r["编号"] for r in migration if r["等级"] == "P1"} == pending.keys(), "Workflow coverage mismatch")
    checks = []
    for item in migration:
        ident = item["编号"]
        selection = definitions[ident]
        runs = selection["runs"]
        listed = {key for run in runs for key in G[run]["files"]}
        links = sorted(n for n in listed if n.endswith(".jsonl") or "/printed-" in n)
        if ident == "E03":
            links.append(aux["injection"])
        if ident == "S09":
            links.extend(f"reports/runs/m36-comparison-{k}.csv" for k in "BC")
        verify(links and all(k in FILES or ROOT / k in OUTPUTS for k in links), "Missing proof " + ident)
        record = dict(编号=ident, 等级=item["等级"], 原操作与用途=item["原操作与用途"],
                      原验收样例=item["隔离验证样例或预期"], 样例状态="通过", 本轮核验范围=selection["scope"],
                      试验目录=" | ".join(runs), 证据相对项目根目录=" | ".join(links))
        checks.append(record)
        if ident in pending:
            pending[ident]["M3验收状态"] = "候选版样例通过"
            pending[ident]["证据相对路径"] = record["证据相对项目根目录"]
    report(MIGRATION / "m3-workflows.csv", "\ufeff" + csv_text(plan))
    report(MIGRATION / "m3-validation.csv", "\ufeff" + csv_text(checks))
    md = ["# M3.6 RC1 工作流验收索引", "",
          "本表对应已确认大纲。合成样例与边界见下表。完整多份证据按项目根目录列在[验收表](m3-validation.csv)。",
          "对照[原始迁移清单](workflows.csv)、[P1 明细](m3-workflows.csv)与[验收报告](../../reports/11-m3-acceptance.md)。",
          "", "宿主为浩辰 CAD 2026 专业版 26.2.0.1226 x64。主通道只计项内验证记录。备用演练、故障注入与测速均单独归档。",
          "", "## P0 回归", ""]
    for tier in ("P0","P1"):
        if tier == "P1":
            md.extend(["","## P1 新增与补齐",""])
        md += ["| 编号 | 判定 | 通过的样例与适用边界 | 本机原始记录 |","|---|---|---|---|"]
        for row in (r for r in checks if r["等级"] == tier):
            refs = row["证据相对项目根目录"].split(" | ")
            anchors = " · ".join(f"[{i}](../../{p})" for i,p in enumerate(refs,1))
            md.append(f'| {row["编号"]} | 样例通过 | {row["本轮核验范围"]} | {anchors} |')
    report(MIGRATION / "m3-validation.md", "\n".join(md) + "\n")
    for path, data in OUTPUTS.items():
        FILES[path.relative_to(ROOT).as_posix()] = sha256(data).hexdigest().upper()
    doc = dict(version=BUILD, sha256=BINARY, procedure="scripts/Audit-M3.py", claims="Specified cases on synthetic drawings only",
               coverage=dict(Counter(c["等级"] for c in checks)), primary=G, separate=aux,
               groups=CONFIGURATION["groups"], evidence=dict(sorted(FILES.items())))
    report(ROOT / "reports/m3-acceptance.json", json.dumps(doc, indent=2, ensure_ascii=False) + "\n")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    group = parser.add_mutually_exclusive_group()
    group.add_argument("--write", action="store_true", help="Produce the local release evidence index and tables")
    group.add_argument("--inspect", action="store_true", help="List outstanding fixtures without changing any file")
    args = parser.parse_args()
    verify_binary()
    remaining = []
    for run, drivers in CONFIGURATION["runs"].items():
        if args.inspect and not (LABS / run / "final.json").is_file():
            remaining.append(run)
            continue
        check_primary(run, drivers)
    for run in EXTRA["H"]:
        if run not in G:
            G[run] = session(run)
    details()
    aux = auxiliary()
    print("Verified primary sessions", len(G), "driver invocations", len(RESULTS))
    if args.inspect:
        print("No output written. Outstanding sessions", remaining)
        return
    index(aux)
    for path, data in OUTPUTS.items():
        if args.write:
            if not path.exists() or path.read_bytes() != data:
                path.write_bytes(data)
        verify(path.read_bytes() == data, "Index differs " + str(path))
    print("Verified 30 P0 + 22 P1 cases, H, separate I, frame timings and the isolated abort. Evidence files", len(FILES))


if __name__ == "__main__":
    main()
