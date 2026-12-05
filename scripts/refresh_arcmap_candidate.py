"""Refresh ArcMap and its runtime entry while reusing the validated Pi build."""

import argparse
import copy
import shutil
import tempfile
import zipfile
from pathlib import Path

from build_release import (
    ROOT, RUNTIME_ZIP, SOURCE_ZIP, digest, inspect_archive, read_json, write_checksums, write_json,
)


def update_runtime_files(path, output):
    runtime = ROOT / "runtime"
    paths = {f"runtime/{file.name}": file for file in runtime.iterdir()
             if file.is_file() and file.suffix in {".mjs", ".json", ".md", ".ps1"}}
    if "runtime/index.mjs" not in paths:
        raise ValueError("The project-local runtime entry is missing.")
    with zipfile.ZipFile(path) as old, zipfile.ZipFile(output, "w", zipfile.ZIP_DEFLATED) as new:
        for name in ("runtime/package.json", "runtime/package-lock.json"):
            if old.read(name) != paths[name].read_bytes():
                raise ValueError(f"{name} changed. Rebuild the runtime distribution.")
        if path.name == RUNTIME_ZIP:
            for package in ("coding-agent", "ai"):
                name = f"runtime/vendor/pi/packages/{package}/dist/index.js"
                if old.read(name) != (ROOT / name).read_bytes():
                    raise ValueError(f"Compiled Pi entry changed: {name}. Rebuild the runtime.")
        for item in old.infolist():
            if item.filename in paths:
                continue
            with old.open(item) as source, new.open(copy.copy(item), "w") as destination:
                shutil.copyfileobj(source, destination, length=1024 * 1024)
        for name, file in paths.items():
            new.write(file, name)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("release", type=Path)
    parser.add_argument("arcmap", type=Path)
    args = parser.parse_args()
    release = args.release.resolve()
    if release.parent != (ROOT / "dist").resolve():
        parser.error("Use a release directory immediately inside the project dist folder.")
    manifest_path = release / "release-manifest.json"
    manifest = read_json(manifest_path)
    metadata = inspect_archive(args.arcmap, "arcmap")
    filename = "GISAgent-ArcMap.esriAddIn"
    with tempfile.TemporaryDirectory(prefix="arcmap-refresh-", dir=release.parent) as temporary:
        staging = Path(temporary)
        for name in (RUNTIME_ZIP, SOURCE_ZIP):
            update_runtime_files(release / name, staging / name)
        shutil.copyfile(args.arcmap, staging / filename)
        for name in (RUNTIME_ZIP, SOURCE_ZIP, filename):
            (staging / name).replace(release / name)
    manifest["platformPackages"] = [{"platform": "arcmap", "file": filename, **metadata}]
    manifest["runtimeEntrySHA256"] = digest(ROOT / "runtime" / "index.mjs")
    write_json(manifest_path, manifest)
    write_checksums(release)
    print(f"Refreshed ArcMap {metadata['version']} and the local Pi runtime entry.")


if __name__ == "__main__":
    main()
