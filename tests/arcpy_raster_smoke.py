# -*- coding: utf-8 -*-
"""Exercise a two-step ArcPy operation with a synthetic raster in a scratch directory."""

from __future__ import print_function

import json
import os
import shutil
import sys
import tempfile

import arcpy
import numpy


def main():
    scratch = tempfile.mkdtemp(prefix="gis-agent-arcpy-")
    try:
        source = os.path.join(scratch, "input.tif")
        projected = os.path.join(scratch, "utm48n.tif")
        final = os.path.join(scratch, "utm48n_resampled.tif")
        print("Preparing synthetic EPSG:4326 raster")
        if len(sys.argv) == 2:
            shutil.copyfile(sys.argv[1], source)
        else:
            raster = arcpy.NumPyArrayToRaster(
                numpy.arange(64, dtype=numpy.int16).reshape((8, 8)),
                arcpy.Point(106.50, 29.50), 0.001, 0.001,
            )
            raster.save(source)
            del raster
            arcpy.DefineProjection_management(source, arcpy.SpatialReference(4326))
        assert arcpy.Describe(source).spatialReference.factoryCode == 4326
        print("Discovering ProjectRaster")
        listed = arcpy.ListTools("ProjectRaster*")
        assert "ProjectRaster_management" in listed, listed
        assert arcpy.Usage("ProjectRaster_management")
        print("Running ProjectRaster and Resample")
        arcpy.ProjectRaster_management(
            source, projected, arcpy.SpatialReference(32648), "NEAREST", 100,
        )
        arcpy.Resample_management(projected, final, "200", "NEAREST")
        description = arcpy.Describe(final)
        assert description.spatialReference.factoryCode == 32648
        assert description.extent.XMin > 500000
        cells = arcpy.RasterToNumPyArray(final)
        assert 0 < cells.size < 64, cells.shape
        install = arcpy.GetInstallInfo()
        print(json.dumps({
            "product": install["ProductName"],
            "version": install["Version"],
            "tools": ["ProjectRaster_management", "Resample_management"],
            "input_epsg": 4326,
            "output_epsg": description.spatialReference.factoryCode,
            "resampled_shape": list(cells.shape),
            "output_xmin": description.extent.XMin,
        }, sort_keys=True))
        del description
        arcpy.ClearWorkspaceCache_management()
    finally:
        shutil.rmtree(scratch)


if __name__ == "__main__":
    main()
