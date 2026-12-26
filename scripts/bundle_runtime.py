"""Build a local runtime ZIP from a verified M2 artifact with the requested permission mode."""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]


def require(ok, reason):
    if not ok:
        raise ValueError(reason)


def sha(data):
    return hashlib.sha256(data).hexdigest().upper()


def read(relative):
    path = ROOT / relative
    require(path.is_file() and path.resolve(strict=True) == path and path.stat().st_nlink == 1,
            f"Missing, redirected or linked input {relative}")
    return path.read_bytes()


def main(*, controlled):
    mode = "controlled" if controlled else "readonly"
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("package", help="Exact artifacts subdirectory, such as m2-0123456789ab")
    args = parser.parse_args()
    require(re.fullmatch("m2-[a-f0-9]{12}", args.package), "Invalid package ID")
    directory = f"artifacts/{args.package}"
    dll = f"{directory}/GcadAI.Plugin.dll"
    meta = json.loads(read(f"{directory}/manifest.json"))
    require(not meta.get("singleFile"), "This release is already a portable DLL. Distribute only GcadAI.Plugin.dll.")
    require(meta.get("labOnly") is False and meta.get("controlledWrite", False) is controlled
            and meta.get("autoSave", False) is False
            and meta["protocol"] == 2 and meta["binary"] == "GcadAI.Plugin.dll",
            "Package mode mismatch or specialized Lab build")
    require(not (ROOT / directory / "inspect.local").exists(), "Do not package a scoped inspection directory")
    require(re.fullmatch(r"0\.2\.0-m2(?:\.\d+)+", meta["version"]), "Unrecognized M2 version")
    source = meta["informationalVersion"].split("+", 1)
    require(len(source) == 2 and source[0] == meta["version"] and re.fullmatch("[a-f0-9]{40}", source[1]),
            "Missing build provenance")
    files = {dll: read(dll), "README.md": read(f"docs/deployment/{mode}.md")}
    require(sha(files[dll]) == meta["sha256"] and args.package == "m2-" + meta["sha256"][:12].lower(),
            "Plugin differs from manifest")
    # Explicit allowlist. Never collect lab drivers, local configuration, the original SDK,
    # drawings, generated receipts, reports, test tokens or installed vendor libraries.
    allowed = ["scripts/gcad.py", "scripts/probe.py", "adapters/gcadai-mcp/server.py",
               "adapters/gcadai-mcp/tools_v2.py", "schemas/request-v2.schema.json", "schemas/response-v2.schema.json"]
    allowed.extend(f"src/gcadai-python/gcadai/{name}.py" for name in
                   ("__init__", "__main__", "cli", "client", "coordinates", "operations", "presentation", "transport"))
    for path in allowed:
        files[path] = read(path)
        committed = subprocess.run(["git", "show", source[1] + ":" + path], cwd=ROOT,
                                   capture_output=True, check=True).stdout
        require(files[path].replace(b"\r\n", b"\n") == committed.replace(b"\r\n", b"\n"),
                f"Runtime and plugin source version differ: {path}")
    record = {key: meta[key] for key in ("product", "version", "informationalVersion", "host", "sdk",
                                         "binary", "sha256", "protocol", "labOnly")}
    record["scope"] = "controlled" if controlled else "read-only"
    if controlled:
        record.update(controlledWrite=True, autoSave=False, excluded=["export_copy","erase_markers","update_shared_definition"])
    files[f"{directory}/manifest.json"] = (json.dumps(record, indent=2) + "\n").encode()
    sums = "".join(f"{sha(files[name])}  {name}\n" for name in sorted(files))
    files["SHA256SUMS.txt"] = sums.encode("ascii")
    dest = ROOT / "artifacts/delivery"
    require(dest.resolve() == dest, "Output directory redirected")
    dest.mkdir(exist_ok=True)
    out = dest / f"GcadAI-{meta['version']}-{mode}-win-x64-{args.package[3:]}.zip"
    if not out.exists():
        with ZipFile(out, "x", compression=ZIP_DEFLATED, compresslevel=9) as archive:
            for name in sorted(files):
                archive.writestr(name, files[name])
    require(out.is_file() and out.resolve(strict=True) == out and out.stat().st_nlink == 1, "Output redirected")
    with ZipFile(out) as archive:
        require(archive.namelist() == sorted(files) and archive.testzip() is None and
                all(archive.read(k) == v for k, v in files.items()), "ZIP contents differ; no file overwritten")
    checksum = sha(out.read_bytes())
    sidecar = out.with_suffix(".zip.sha256")
    line = f"{checksum}  {out.name}\n".encode("ascii")
    if not sidecar.exists():
        with sidecar.open("xb") as data:
            data.write(line)
    require(read(sidecar.relative_to(ROOT)) == line, "Unexpected existing checksum file")
    print(json.dumps({"file": str(out.relative_to(ROOT)), "sha256": checksum, "files": len(files),
                      "bytes": out.stat().st_size, "scope": record["scope"]}, indent=2))


def build(*, controlled):
    try:
        main(controlled=controlled)
    except (ValueError, OSError, KeyError, subprocess.CalledProcessError) as exc:
        sys.exit(str(exc))
