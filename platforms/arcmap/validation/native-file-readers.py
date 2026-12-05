"""Exercise the actual native readers on synthetic, non-scientific fixtures.

Run with the delivered portable raster/python.exe; no QGIS/ArcPy environment.
The native harness must have the shipped worker scripts beside its executable.
"""
import hashlib
import json
from pathlib import Path
import subprocess
import sys

from pypdf import PdfWriter
from pypdf.generic import DecodedStreamObject, DictionaryObject, NameObject

folder = Path(sys.argv[1]).resolve()
harness = Path(sys.argv[2]).resolve()
folder.mkdir(parents=True, exist_ok=True)
if (folder / "native-file-readers.json").exists():
    raise RuntimeError("Choose a fresh evidence folder.")


def invoke(*arguments):
    subprocess.run([str(harness), str(folder), *arguments], check=True,
                   timeout=45, creationflags=subprocess.CREATE_NO_WINDOW)


invoke("--file-readers-only")
assert json.loads((folder / "ui-report.json").read_text(encoding="utf-8"))["passed"]
pdf = folder / "reader-fixtures" / "validation-note.pdf"
writer = PdfWriter()
page = writer.add_blank_page(width=600, height=800)
font = DictionaryObject({NameObject("/Type"): NameObject("/Font"),
                        NameObject("/Subtype"): NameObject("/Type1"),
                        NameObject("/BaseFont"): NameObject("/Helvetica")})
page[NameObject("/Resources")] = DictionaryObject({NameObject("/Font"): DictionaryObject({NameObject("/F1"): writer._add_object(font)})})
stream = DecodedStreamObject()
stream.set_data(b"BT /F1 10 Tf 20 700 Td (SYNTHETIC_VALIDATION_NOTE: reference distance 342 metres.) Tj ET")
page[NameObject("/Contents")] = writer._add_object(stream)
writer.write(pdf)
cases = []
for path, expected in [(pdf, "342 metres"), (folder / "reader-fixtures" / "report.docx", "来源可追踪")]:
    before = hashlib.sha256(path.read_bytes()).hexdigest()
    request = folder / "file-reader-input.json"
    request.write_text(json.dumps({"name": "gis_read_file", "arguments": {"path": str(path)}}), encoding="utf-8")
    invoke("--library-call", str(request))
    result = json.loads((folder / "library-call-result.json").read_text(encoding="utf-8"))
    assert expected in json.dumps(result, ensure_ascii=False), result
    assert hashlib.sha256(path.read_bytes()).hexdigest() == before
    cases.append(dict(file=path.name, passed=True, originalUnchanged=True, result=result))
(folder / "native-file-readers.json").write_text(json.dumps(dict(
    passed=True, cases=cases, scope="Actual native gis_read_file callbacks on synthetic PDF and DOCX fixtures; not a published-paper interpretation or GIS-analysis acceptance."), ensure_ascii=False, indent=2), encoding="utf-8")
print(json.dumps(dict(passed=True, formats=[case["file"] for case in cases])))
