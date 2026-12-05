"""Build the local Windows x64 raster runtime from verified upstream archives."""
import argparse
import hashlib
import json
from pathlib import Path, PurePosixPath
import shutil
import subprocess
import tempfile
from zipfile import ZipFile

PYTHON = ("python-3.12.10-embed-amd64.zip", "4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3")
WHEELS = {
    "affine-3.0.1-py3-none-any.whl": "cda3b303325e7bf2bf34817e68753a0d1c4cacbdd451fe67c4878dc2ecbaa540",
    "attrs-26.1.0-py3-none-any.whl": "c647aa4a12dfbad9333ca4e71fe62ddc36f4e63b2d260a37a8b83d2f043ac309",
    "certifi-2026.11.20-py3-none-any.whl": "7422df25243767b9877031a2248cb14d09ddac9beee846f4cef3d5c9191d488f",
    "click-8.5.1-py3-none-any.whl": "8bb5376d2006950386f8c6427613334a2acadc5f559cb80e638d00b4df957e37",
    "cligj-0.7.2-py3-none-any.whl": "c1ca117dbce1fe20a5809dc96f01e1c2840f6dcc939b3ddbb1111bf330ba82df",
    "numpy-2.2.6-cp312-cp312-win_amd64.whl": "c1f9540be57940698ed329904db803cf7a402f3fc200bfe599334c9bd84a40b2",
    "pyparsing-3.3.3-py3-none-any.whl": "ece8c00a69cf01b45d0b1dedabb469c90d8caf996d4fda40f147627a122849a4",
    "rasterio-1.5.0-cp312-cp312-win_amd64.whl": "ac8d04eee66ca8060763ead607800e5611d857dd005905d920365e24a16ba20a",
}


def extract(archive, expected, root, wheel=False):
    with archive.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != expected:
            raise ValueError("SHA-256 mismatch: " + archive.name)
    with ZipFile(archive) as package:
        for entry in package.infolist():
            relative = PurePosixPath(entry.filename)
            if relative.is_absolute() or ".." in relative.parts or "\\" in entry.filename:
                raise ValueError("Unexpected archive entry: " + entry.filename)
            if entry.is_dir():
                continue
            parts = relative.parts
            if wheel and parts[0].endswith(".data"):
                if parts[1] not in {"purelib", "platlib"}:
                    continue
                parts = parts[2:]
            destination = root.joinpath(*parts)
            destination.parent.mkdir(parents=True, exist_ok=True)
            with package.open(entry) as source, destination.open("wb") as output:
                shutil.copyfileobj(source, output)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("archives", type=Path, help="Directory containing the official Python ZIP and a wheels/ folder")
    parser.add_argument("--output", type=Path, default=Path(__file__).parent / "out")
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="gis-agent-raster-") as directory:
        stage = Path(directory)
        raster = stage / "raster"
        extract(args.archives / PYTHON[0], PYTHON[1], raster)
        site = raster / "Lib" / "site-packages"
        for filename, digest in WHEELS.items():
            extract(args.archives / "wheels" / filename, digest, site, wheel=True)
        vendor = Path(__file__).parent / "vendor"
        shutil.copytree(vendor / "pypdf", site / "pypdf")
        shutil.copyfile(vendor / "pypdf-source.json", raster / "pypdf-source.json")
        (raster / "python312._pth").write_text("python312.zip\n.\nLib/site-packages\n", encoding="ascii")
        (raster / "GIS-Agent-raster-sources.json").write_text(
            json.dumps({"python": dict([PYTHON]), "wheels": WHEELS}, indent=2) + "\n", encoding="utf-8")
        (raster / "gis-agent-runtime-install.json").write_text(
            json.dumps({"product": "GIS Agent", "component": "raster", "version": "0.2.0"}) + "\n", encoding="utf-8")
        subprocess.run([str(raster / "python.exe"), "-c",
                        "import rasterio,pypdf; assert rasterio.__version__ == '1.5.0'; assert pypdf.__version__ == '6.17.0'; print(rasterio.__gdal_version__)"],
                       cwd=stage, check=True)
        print(shutil.make_archive(str(args.output.resolve() / "GisAgent.Raster.win-x64"), "zip", stage))


if __name__ == "__main__":
    main()
