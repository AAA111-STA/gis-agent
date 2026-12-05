"""Build the local QGIS install-from-ZIP plugin package."""

import argparse
import hashlib
from pathlib import Path
from zipfile import ZIP_DEFLATED, ZipFile, ZipInfo


def package(destination):
    source = Path(__file__).resolve().parent / "gis_agent_qgis"
    destination.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(destination, "w", ZIP_DEFLATED) as archive:
        for path in sorted(source.iterdir()):
            if path.is_file() and path.suffix in (".py", ".txt"):
                entry = ZipInfo(f"{source.name}/{path.name}", (2026, 11, 24, 0, 0, 0))
                entry.compress_type = ZIP_DEFLATED
                archive.writestr(entry, path.read_bytes())
    with ZipFile(destination) as archive:
        assert archive.testzip() is None
        assert f"{source.name}/metadata.txt" in archive.namelist()
    return hashlib.sha256(destination.read_bytes()).hexdigest()


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("destination", nargs="?", type=Path,
                        default=Path(__file__).resolve().parent / "artifacts" / "gis_agent_qgis-0.1.1.zip")
    target = parser.parse_args().destination.resolve()
    print(f"{package(target)}  {target}")
