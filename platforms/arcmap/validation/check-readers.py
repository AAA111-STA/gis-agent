"""Check the shipped PDF/statistics worker using its extracted portable Python."""
import json
import math
from pathlib import Path
import subprocess
import sys
from zipfile import ZipFile
from pypdf import PdfWriter
from pypdf.generic import DictionaryObject, NameObject, DecodedStreamObject

folder = Path(sys.argv[1]).resolve()
folder.mkdir(parents=True, exist_ok=True)
platform = Path(__file__).resolve().parents[1]
with ZipFile(platform / "out/GisAgent.Raster.win-x64.zip") as archive:
    archive.extractall(folder / "portable")
python = folder / "portable/raster/python.exe"
pdf = folder / "long-page.pdf"
writer = PdfWriter()
page = writer.add_blank_page(width=600, height=800)
font = DictionaryObject({NameObject("/Type"): NameObject("/Font"), NameObject("/Subtype"): NameObject("/Type1"), NameObject("/BaseFont"): NameObject("/Helvetica")})
page[NameObject("/Resources")] = DictionaryObject({NameObject("/Font"): DictionaryObject({NameObject("/F1"): writer._add_object(font)})})
content = "GIS_RESULT_42 " * 5000
stream = DecodedStreamObject()
stream.set_data(("BT /F1 10 Tf 20 700 Td (" + content + ") Tj ET").encode())
page[NameObject("/Contents")] = writer._add_object(stream)
writer.write(pdf)


def request(name, data):
    source, target = folder / (name + "-request.json"), folder / (name + "-result.json")
    source.write_text(json.dumps(dict(engine="gdal", **data)), encoding="utf-8")
    subprocess.run([str(python), str(platform / "gp_worker.py"), str(source), str(target)], check=True, timeout=45)
    result = json.loads(target.read_text(encoding="utf-8"))
    assert "error" not in result, result
    return result


read = ""
page_no, offset = 1, 0
for index in range(64):
    result = request("pdf-" + str(index), dict(action="pdf", source=str(pdf), startPage=page_no, startCharacter=offset, limit=1))
    read += result["pages"][0]["text"]
    if not result["hasMore"]:
        break
    page_no, offset = result["nextPage"], result["nextCharacter"]
assert read.strip() == content.strip(), (len(read), len(content))
stats = request("statistics", dict(action="statistics", source="F:/Temp/GISAgent-ArcMap-20261127-final/source_4326.tif"))
band = stats["bands"][0]
assert band["validPixels"] == 400 and band["invalidPixels"] == 0
assert band["minimum"] == 0 and band["maximum"] == 399
assert math.isclose(band["mean"], 199.5)
assert math.isclose(band["standardDeviation"], math.sqrt((400 ** 2 - 1) / 12))
proof = dict(pdfPages=1, pdfCharacters=len(read), pdfContinuedWithoutLoss=True,
             rasterStatistics=band, includesValidZero=True, portablePython=str(python))
(folder / "reader-worker-report.json").write_text(json.dumps(proof, indent=2) + "\n", encoding="utf-8")
print(json.dumps(proof, indent=2))
