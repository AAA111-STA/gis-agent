"""Check outputs from the synthetic ArcGIS Pro reprojection and copy chain."""

import json
import sys
from pathlib import Path

import arcpy

root = Path(sys.argv[1]).resolve()
prefix = root / "source" / "fixture_wgs84.tif"
paths = [prefix, root / "projected_utm48.tif", root / "copied_utm48.tif"]
checks = []
for path, expected in zip(paths, [4326, 32648, 32648]):
    if not arcpy.Exists(str(path)):
        raise AssertionError("Missing dataset " + str(path))
    raster = arcpy.Raster(str(path))
    check = {
        "path": str(path),
        "wkid": raster.spatialReference.factoryCode,
        "width": raster.width,
        "height": raster.height,
        "meanCellWidth": raster.meanCellWidth,
    }
    checks.append(check)
    if check["wkid"] != expected or check["width"] <= 0 or check["height"] <= 0:
        raise AssertionError(check)
assert checks[1]["width"] == checks[2]["width"]
assert checks[1]["height"] == checks[2]["height"]
print(json.dumps(checks, ensure_ascii=True, indent=2))
