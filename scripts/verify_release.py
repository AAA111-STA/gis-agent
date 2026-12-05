"""Verify checksums, package structure and project-local Pi provenance."""

import argparse
import hashlib
import json
import zipfile
from pathlib import Path, PurePosixPath

from build_release import PI_COMMIT, RUNTIME_ZIP, SOURCE_ZIP, digest, inspect_archive, read_json


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    release = parser.parse_args().directory.resolve()
    checksums = {}
    for record in (release / "SHA256SUMS.txt").read_text(encoding="utf-8-sig").splitlines():
        expected, name = record.split("  ", 1)
        relative = PurePosixPath(name)
        if relative.is_absolute() or ".." in relative.parts or name in checksums or "\\" in name or ":" in name:
            raise ValueError(f"Invalid checksum entry: {name}")
        checksums[name] = expected
        if digest(release / name) != expected:
            raise ValueError(f"Checksum mismatch: {name}")
    actual_packages = {item.relative_to(release).as_posix() for item in release.rglob("*")
                       if item.is_file()} - {"SHA256SUMS.txt"}
    if actual_packages != set(checksums):
        raise ValueError("The release's top-level files do not match its checksum list.")

    manifest = read_json(release / "release-manifest.json")
    if manifest["pi"]["sourceCommit"] != PI_COMMIT:
        raise ValueError("Unexpected Pi source commit.")
    for package in manifest["platformPackages"]:
        metadata = inspect_archive(release / package["file"], package["platform"])
        if any(package[key] != value for key, value in metadata.items()):
            raise ValueError(f"Platform manifest mismatch: {package['file']}")

    vendor = "runtime/vendor/pi/"
    with zipfile.ZipFile(release / RUNTIME_ZIP) as archive:
        files = set(archive.namelist())
        required = {
            "node/LICENSE", "node/node.exe", "runtime/index.mjs", "runtime/vendor/pi-source.md",
            "runtime/pi-workspace-links.json", "runtime/notices/npm-dependencies.json",
            vendor + "LICENSE", vendor + "packages/coding-agent/dist/index.js",
            vendor + "packages/ai/dist/index.js",
        }
        if not required <= files or archive.testzip() is not None:
            raise ValueError("Runtime archive lacks a required file or failed its integrity check.")
        entry_hash = hashlib.sha256(archive.read("runtime/index.mjs")).hexdigest()
        if manifest.get("runtimeEntrySHA256", entry_hash) != entry_hash:
            raise ValueError("Runtime entry differs from the release manifest.")
        links = json.loads(archive.read("runtime/pi-workspace-links.json"))
        for entry in links:
            alias = vendor + entry["alias"] + "/package.json"
            workspace = vendor + entry["workspace"] + "/package.json"
            if alias in files or workspace not in files:
                raise ValueError(f"Workspace alias does not resolve solely to its source: {entry['alias']}")
        inventory = json.loads(archive.read("runtime/notices/npm-dependencies.json"))
        for item in inventory:
            if item["name"].startswith("@earendil-works/pi-") and item["source"] != "local Pi workspace":
                raise ValueError(f"Unexpected registry package: {item['name']}")

    with zipfile.ZipFile(release / SOURCE_ZIP) as archive:
        files = set(archive.namelist())
        required = {
            "runtime/index.mjs", "runtime/build.mjs", "runtime/README.md",
            "runtime/vendor/pi-source.md", vendor + "LICENSE", vendor + "package-lock.json",
        }
        if not required <= files or archive.testzip() is not None:
            raise ValueError("Source archive lacks provenance/build inputs or failed its integrity check.")
        if hashlib.sha256(archive.read("runtime/index.mjs")).hexdigest() != entry_hash:
            raise ValueError("Runtime and source archives contain different bridge entry files.")
        if not any(name.startswith(vendor + "packages/coding-agent/src/") for name in files):
            raise ValueError("Pi Coding Agent TypeScript source is absent.")
    print(f"PASS: {len(checksums)} checksums, {len(manifest['platformPackages'])} native packages, "
          f"{len(links)} local workspace aliases and the Pi source archive.")


if __name__ == "__main__":
    main()
