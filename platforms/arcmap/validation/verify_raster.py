"""Verify native-workflow outputs, including pixels and validity masks."""
import json
from pathlib import Path
import sys
import numpy as np
import rasterio
from rasterio.warp import transform

root = Path(sys.argv[1])
proof = {}
evidence = root / "native-evidence.json"
natural_method = "near"
if evidence.exists():
    trace = json.loads(evidence.read_text(encoding="utf-8"))
    for event in trace.get("natural", {}).get("toolEvents", []):
        if event.get("event") == "tool_call" and event.get("name") == "gis_project_raster":
            natural_method = event["arguments"].get("resampling", "near")
with rasterio.open(root / "source_4326.tif") as source:
    original = source.read(1)
    for filename in ("projected_32648.tif", "verified_copy.tif", "qwen_32648.tif"):
        path = root / filename
        if not path.exists():
            continue
        with rasterio.open(path) as result:
            assert result.crs.to_epsg() == 32648, filename
            assert result.count == source.count, filename
            values = result.read(1)
            mask = result.dataset_mask() > 0
            rows, cols = np.where(mask)
            xs, ys = rasterio.transform.xy(result.transform, rows, cols)
            longitude, latitude = transform(result.crs, source.crs, xs, ys)
            method = natural_method if filename == "qwen_32648.tif" else "near"
            if method == "near":
                src_rows, src_cols = rasterio.transform.rowcol(source.transform, longitude, latitude)
                expected = original[np.array(src_rows), np.array(src_cols)]
            elif method == "bilinear":
                # Independent inverse-coordinate interpolation of the four source cells.
                col, row = (~source.transform) * (np.array(longitude), np.array(latitude))
                col, row = np.clip(col - 0.5, 0, source.width - 1), np.clip(row - 0.5, 0, source.height - 1)
                left, top = col.astype(int), row.astype(int)
                right, bottom = np.minimum(left + 1, source.width - 1), np.minimum(top + 1, source.height - 1)
                dx, dy = col - left, row - top
                expected = ((1 - dy) * ((1 - dx) * original[top, left] + dx * original[top, right]) +
                            dy * ((1 - dx) * original[bottom, left] + dx * original[bottom, right]))
                if np.issubdtype(values.dtype, np.integer):
                    expected = np.rint(expected).astype(values.dtype)
            else:
                raise AssertionError("Independent verification is not implemented for " + method)
            matches = np.isclose(values[mask], expected, rtol=0, atol=1e-5)
            assert matches.all(), filename + " resampled pixels differ"
            proof[filename] = {
                "epsg": result.crs.to_epsg(), "width": result.width, "height": result.height,
                "validPixels": int(mask.sum()), "invalidPixels": int((~mask).sum()),
                "minimum": float(values[mask].min()), "maximum": float(values[mask].max()),
                "resampling": method, "independentPixelMatches": int(matches.sum()),
                "engine": rasterio.__version__ + " / GDAL " + rasterio.__gdal_version__,
            }
assert "projected_32648.tif" in proof and "verified_copy.tif" in proof
with rasterio.open(root / "projected_32648.tif") as projected, rasterio.open(root / "verified_copy.tif") as copied:
    assert np.array_equal(projected.read(), copied.read()), "Copy changed pixels."
    assert np.array_equal(projected.dataset_mask(), copied.dataset_mask()), "Copy changed masks."
(root / "pixel-verification.json").write_text(json.dumps(proof, indent=2) + "\n", encoding="utf-8")
print(json.dumps(proof, indent=2))
