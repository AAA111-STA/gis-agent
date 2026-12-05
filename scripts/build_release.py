"""Build the Windows x64 local distribution from the platform owners' native packages."""

import argparse
import configparser
import hashlib
import json
import os
import re
import shutil
import subprocess
import tempfile
import zipfile
from pathlib import Path, PurePosixPath
from xml.etree import ElementTree


ROOT = Path(__file__).resolve().parents[1]
NODE_VERSION = "24.16.0"
NODE_ZIP_SHA256 = "edaca9bd58ec8e92037dac4e877d52f6b8f430b81c18b57e264b4e2fb111cd56"
RUNTIME_ZIP = "GISAgent-Runtime-win-x64.zip"
SOURCE_ZIP = "GISAgent-Pi-Source.zip"
PI_DIR = ROOT / "runtime" / "vendor" / "pi"
PI_COMMIT = "faac585884ae2c013a6b1400f3e9e77f10b34bac"
NOTICE = re.compile(r"^(licen[cs]e|licen[cs]es|notice|copying|copyright)([._-].*)?$", re.I)


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def write_json(path, data):
    path.write_text(json.dumps(data, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def inspect_archive(path, kind):
    with zipfile.ZipFile(path) as archive:
        files = {}
        for member in archive.infolist():
            relative = PurePosixPath(member.filename.replace("\\", "/"))
            if relative.is_absolute() or ".." in relative.parts or ":" in str(relative):
                raise ValueError(f"Unsafe package member: {member.filename}")
            if (member.external_attr >> 16) & 0o170000 == 0o120000:
                raise ValueError(f"Unexpected symbolic link: {member.filename}")
            if not member.is_dir():
                key = str(relative).lower()
                if key in files:
                    raise ValueError(f"Duplicate package member: {member.filename}")
                files[key] = member.filename
        if archive.testzip() is not None:
            raise ValueError(f"Corrupt archive: {path.name}")
        if kind == "qgis":
            required = {"gis_agent_qgis/metadata.txt", "gis_agent_qgis/__init__.py"}
            if not required <= files.keys() or any(not item.startswith("gis_agent_qgis/") for item in files):
                raise ValueError("The QGIS ZIP must contain exactly one gis_agent_qgis plugin tree.")
            metadata = configparser.ConfigParser(interpolation=None)
            metadata.read_string(archive.read(files["gis_agent_qgis/metadata.txt"]).decode("utf-8-sig"))
            return {
                "version": metadata["general"]["version"],
                "manifestMinimum": metadata["general"]["qgisMinimumVersion"],
                "manifestMaximum": metadata["general"].get("qgisMaximumVersion"),
            }
        required = "config.xml" if kind == "arcmap" else "config.daml"
        if required not in files or not any(item.endswith(".dll") for item in files):
            raise ValueError(f"{path.name} lacks {required} or the add-in assembly.")
        names = {PurePosixPath(item).name for item in files}
        if any(name.startswith(("esri.arcgis.", "arcgis.core.", "arcgis.desktop.")) for name in names):
            raise ValueError(f"{path.name} includes ArcGIS host assemblies.")
        config = ElementTree.fromstring(archive.read(files[required]))
        if kind == "arcmap":
            if "newtonsoft.json.dll" in names and "third_party_notices.md" not in files:
                raise ValueError("ArcMap contains Newtonsoft.Json without an accompanying notice.")
            return {"version": config.findtext("{*}Version"),
                    "manifestTarget": config.find("{*}Targets/{*}Target").attrib["version"]}
        info = config.find("{*}AddInInfo")
        return {"version": info.attrib["version"], "manifestTarget": info.attrib["desktopVersion"]}


def make_zip(source, output):
    with zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for path in sorted(source.rglob("*")):
            if path.is_symlink():
                raise ValueError(f"Cannot package a symbolic link: {path}")
            if path.is_file():
                archive.write(path, path.relative_to(source).as_posix())


def write_checksums(output):
    manifest = output / "SHA256SUMS.txt"
    checksums = [
        f"{digest(file)}  {file.relative_to(output).as_posix()}"
        for file in sorted(output.rglob("*")) if file.is_file() and file != manifest
    ]
    manifest.write_text("\n".join(checksums) + "\n", encoding="utf-8")


def inventory_packages(runtime, destination):
    lock = read_json(runtime / "package-lock.json")
    inventory = []
    for index, (location, entry) in enumerate(lock["packages"].items()):
        relative = PurePosixPath(location)
        if "node_modules" not in relative.parts:
            continue
        if relative.is_absolute() or ".." in relative.parts or "\\" in location:
            raise ValueError(f"Invalid dependency location: {location}")
        package = runtime / relative
        metadata_path = package / "package.json"
        if not metadata_path.exists():
            continue
        metadata = read_json(metadata_path)
        if not entry.get("link") and metadata["version"] != entry["version"]:
            raise ValueError(f"Unexpected installed dependency version: {location}")
        notices = []
        for notice in sorted(package.iterdir()):
            if not notice.is_file() or not NOTICE.match(notice.name):
                continue
            target = destination / "licenses" / f"{index:03}" / notice.name
            target.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(notice, target)
            notices.append(target.relative_to(destination).as_posix())
        if entry.get("link") and metadata["name"].startswith("@earendil-works/pi-"):
            notices.append("../vendor/pi/LICENSE")
        if not notices and metadata["name"].startswith("@aws-sdk/"):
            aws_license = runtime / "node_modules" / "@aws-sdk" / "core" / "LICENSE"
            if aws_license.is_file():
                notices.append("../vendor/pi/node_modules/@aws-sdk/core/LICENSE")
        inventory.append({
            "name": metadata["name"],
            "version": metadata["version"],
            "license": metadata.get("license", entry.get("license")),
            "path": location,
            "notices": notices,
            "source": "local Pi workspace" if entry.get("link") else "npm locked dependency",
        })
    write_json(destination / "npm-dependencies.json", inventory)
    return inventory


def copy_runtime_files(runtime):
    source = ROOT / "runtime"
    runtime.mkdir()
    for path in source.iterdir():
        if path.is_file() and path.suffix.lower() in {".mjs", ".json", ".md", ".ps1"}:
            shutil.copyfile(path, runtime / path.name)


def workspace_links(vendor):
    lock = read_json(vendor / "package-lock.json")
    links = []
    for location, entry in lock["packages"].items():
        if not entry.get("link"):
            continue
        link = vendor / location
        if not link.exists():
            continue
        source = (vendor / entry["resolved"]).resolve()
        if not source.is_relative_to(vendor.resolve()) or link.resolve() != source:
            raise ValueError(f"Workspace alias points outside its expected Pi source: {location}")
        if not link.is_junction() and not link.is_symlink():
            raise ValueError(f"Expected a workspace alias: {location}")
        links.append({"alias": location, "workspace": entry["resolved"]})
    return links


def copy_pi_provenance(runtime):
    source = PI_DIR.parent / "pi-source.md"
    if PI_COMMIT not in source.read_text(encoding="utf-8"):
        raise ValueError("Pi provenance no longer matches the release source commit.")
    shutil.copyfile(source, runtime / "vendor" / source.name)


def make_source_archive(staging, output):
    runtime = staging / "runtime"
    copy_runtime_files(runtime)
    shutil.copytree(PI_DIR, runtime / "vendor" / "pi", ignore=shutil.ignore_patterns(
        "node_modules", ".git", "dist", "coverage", "*.tsbuildinfo",
    ))
    copy_pi_provenance(runtime)
    make_zip(staging, output / SOURCE_ZIP)


def prepare_runtime(stage, node_zip, output):
    if digest(node_zip) != NODE_ZIP_SHA256:
        raise ValueError(f"Expected the official Node.js {NODE_VERSION} Windows x64 ZIP.")
    runtime = stage / "runtime"
    copy_runtime_files(runtime)
    node = stage / "node"
    node.mkdir()
    with zipfile.ZipFile(node_zip) as archive:
        for filename in ("node.exe", "LICENSE"):
            data = archive.read(f"node-v{NODE_VERSION}-win-x64/{filename}")
            (node / filename).write_bytes(data)
    vendor = runtime / "vendor" / "pi"
    if not (PI_DIR / "packages" / "coding-agent" / "dist" / "index.js").is_file():
        raise ValueError("Build the project-local Pi workspace before packaging.")
    entry = (runtime / "index.mjs").read_text(encoding="utf-8")
    if "./vendor/pi/packages/coding-agent/dist/index.js" not in entry:
        raise ValueError("The runtime does not directly load the built project-local Pi entry.")
    if any("@earendil-works/pi-" in name for name in read_json(runtime / "package-lock.json")["packages"]):
        raise ValueError("The GIS Agent runtime still has a separate Pi package dependency.")
    shutil.copytree(PI_DIR, vendor, ignore=shutil.ignore_patterns(
        "node_modules", ".git", "coverage", "*.tsbuildinfo",
    ))
    copy_pi_provenance(runtime)

    npm = shutil.which("npm.cmd")
    if not npm:
        raise ValueError("The release build requires npm.cmd.")
    scope = ["--workspace", "@earendil-works/pi-coding-agent", "--include-workspace-root=false"]
    subprocess.run([
        npm, "ci", "--omit=dev", "--ignore-scripts", "--no-audit", "--no-fund", *scope,
    ], cwd=vendor, check=True)
    subprocess.run([npm, "ls", "--all", "--omit=dev", "--json", *scope],
                   cwd=vendor, check=True, stdout=subprocess.DEVNULL)
    links = workspace_links(vendor)
    if not links:
        raise ValueError("No local Pi workspaces were linked in the production install.")
    write_json(runtime / "pi-workspace-links.json", links)
    notices = runtime / "notices"
    notices.mkdir()
    inventory = inventory_packages(vendor, notices)
    published_pi = [item["name"] for item in inventory if item["name"].startswith("@earendil-works/pi-")
                    and item["source"] != "local Pi workspace"]
    if published_pi:
        raise ValueError(f"Registry Pi packages found in the installed runtime: {published_pi}")
    for component in (runtime, node):
        write_json(component / "gis-agent-runtime-install.json", {
            "product": "GIS Agent", "component": component.name,
            "version": read_json(runtime / "package.json")["version"],
        })

    env = dict(os.environ, GIS_AGENT_TEST_ENTRY=str(runtime / "index.mjs"),
               GIS_AGENT_EXPECT_PI_SOURCE_COMMIT=PI_COMMIT)
    test = subprocess.run(
        [str(node / "node.exe"), "--test", str(ROOT / "tests" / "runtime-contract.test.mjs")],
        env=env, text=True, encoding="utf-8", errors="replace", capture_output=True,
    )
    (output / "runtime-contract.txt").write_text(test.stdout + test.stderr, encoding="utf-8")
    if test.returncode != 0:
        print(test.stdout + test.stderr)
    test.check_returncode()
    for entry in links:
        link = vendor / entry["alias"]
        if link.is_junction():
            link.rmdir()
        else:
            link.unlink()
    make_zip(stage, output / RUNTIME_ZIP)
    return inventory


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--node-zip", required=True, type=Path)
    parser.add_argument("--arcmap", type=Path)
    parser.add_argument("--pro", type=Path)
    parser.add_argument("--qgis", type=Path)
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    output = args.output.resolve()
    dist = (ROOT / "dist").resolve()
    if output.parent != dist:
        parser.error("Use a new immediate child directory of the project dist folder.")
    dist.mkdir(exist_ok=True)
    output.mkdir()

    packages = {
        "arcmap": (args.arcmap, "GISAgent-ArcMap.esriAddIn"),
        "pro": (args.pro, "GISAgent-ArcGISPro.esriAddInX"),
        "qgis": (args.qgis, "GISAgent-QGIS.zip"),
    }
    published = []
    for kind, (source, target) in packages.items():
        if source:
            metadata = inspect_archive(source, kind)
            shutil.copyfile(source, output / target)
            published.append({"platform": kind, "file": target, **metadata})

    with tempfile.TemporaryDirectory(prefix="gis-release-") as staging:
        inventory = prepare_runtime(Path(staging), args.node_zip, output)
    with tempfile.TemporaryDirectory(prefix="gis-source-") as staging:
        make_source_archive(Path(staging), output)
    for source in sorted((ROOT / "installer").iterdir()):
        if source.is_file():
            shutil.copyfile(source, output / source.name)
    write_json(output / "release-manifest.json", {
        "node": {"version": NODE_VERSION, "upstreamArchiveSHA256": NODE_ZIP_SHA256},
        "runtimeVersion": read_json(ROOT / "runtime" / "package.json")["version"],
        "pi": {
            "version": read_json(PI_DIR / "packages" / "coding-agent" / "package.json")["version"],
            "runtimeEntry": "runtime/vendor/pi/packages/coding-agent/dist/index.js",
            "sourceCommit": PI_COMMIT,
            "license": "MIT",
            "sourceArchive": SOURCE_ZIP,
        },
        "platformPackages": published,
        "runtimeDependencyCount": len(inventory),
        "dependenciesWithoutSeparateNotice": [
            f"{package['name']}@{package['version']}" for package in inventory if not package["notices"]
        ],
    })
    write_checksums(output)
    print(output)


if __name__ == "__main__":
    main()
