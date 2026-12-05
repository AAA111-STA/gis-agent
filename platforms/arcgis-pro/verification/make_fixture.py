"""Create the small ArcGIS Pro native integration fixture with ArcPy."""

import json
import shutil
import sys
from pathlib import Path

import arcpy
import numpy


def build(root, blank, roads):
    root.mkdir(parents=True, exist_ok=True)
    source = root / "source"
    source.mkdir(exist_ok=True)
    for component in roads.parent.glob(roads.stem + ".*"):
        shutil.copy2(component, source / component.name)

    workspace = root / "agent_test.gdb"
    if not workspace.exists():
        arcpy.management.CreateFileGDB(str(root), workspace.name)

    image = source / "fixture_wgs84.tif"
    raster = arcpy.NumPyArrayToRaster(numpy.arange(1600, dtype="int32").reshape(40, 40),
                                      arcpy.Point(105.5, 29.4), 0.0025, 0.0025)
    raster.save(str(image))
    arcpy.management.DefineProjection(str(image), arcpy.SpatialReference(4326))
    arcpy.management.CopyFeatures(str(source / roads.name), str(workspace / "reference_roads"))
    (root / "research-result.csv").write_text("sample,value\nalpha,1\n", encoding="utf8")

    project = arcpy.mp.ArcGISProject(str(blank))
    for old in project.listMaps():
        project.deleteItem(old)
    map_view = project.createMap("Agent Test")
    for layer in map_view.listLayers():
        map_view.removeLayer(layer)
    map_view.addDataFromPath(str(source / roads.name))
    map_view.addDataFromPath(str(image))
    project.defaultGeodatabase = str(workspace)
    target = root / "GISAgentPro_Native.aprx"
    project.saveACopy(str(target))
    del project
    completed = arcpy.mp.ArcGISProject(str(target))
    completed.listMaps("Agent Test")[0].openView()
    completed.save()
    print(json.dumps({"project": str(target), "database": str(workspace), "input": str(image)}, ensure_ascii=True))


if __name__ == "__main__":
    build(*(Path(value).resolve() for value in sys.argv[1:]))
