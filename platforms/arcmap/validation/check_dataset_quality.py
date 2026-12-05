"""Deterministic real-pixel regression; no ArcMap or user data is opened."""
import importlib.util
import json
from pathlib import Path
import sys
import tempfile
import unittest
import numpy as np
import rasterio
from rasterio.transform import from_origin
from rasterio.warp import calculate_default_transform, reproject, Resampling

platform = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(platform))
from dataset_quality import raster_quality


class QualityChecks(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='gis-quality-')
        self.folder = Path(self.temporary.name)
        self.source = self.folder / 'source.tif'
        self.values = np.arange(400, dtype='float32').reshape(20, 20)
        self.profile = dict(driver='GTiff', width=20, height=20, count=1, dtype='float32', crs='EPSG:4326', transform=from_origin(104, 31, .01, .01))
        self.write(self.source, self.values)

    def tearDown(self):
        self.temporary.cleanup()

    def write(self, path, values, **changes):
        profile = dict(self.profile, **changes)
        with rasterio.open(path, 'w', **profile) as target:
            target.write(values, 1)

    def test_valid_zero_is_preserved_and_statistics_are_exact(self):
        result = raster_quality(str(self.source), {'wkid': 4326, 'width': 20, 'height': 20})
        self.assertEqual(result['status'], 'passed')
        band = result['details']['bands'][0]
        self.assertEqual((band['validPixels'], band['zeroPixels'], band['minimum'], band['maximum']), (400, 1, 0, 399))
        self.assertAlmostEqual(band['mean'], float(self.values.mean()))

    def test_all_nodata_and_wrong_reference_fail(self):
        path = self.folder / 'nodata.tif'
        self.write(path, np.full((20,20), -9999, dtype='float32'), nodata=-9999)
        result = raster_quality(str(path), {'wkid': 32648})
        self.assertEqual(result['status'], 'failed')
        self.assertEqual(result['details']['bands'][0]['validPixels'], 0)
        self.assertTrue(any(item['name'] == 'expected_wkid' and item['status'] == 'failed' for item in result['checks']))

    def test_legitimate_all_zero_requires_review_instead_of_false_corruption(self):
        path = self.folder / 'zero.tif'
        self.write(path, np.zeros((20,20), dtype='float32'))
        self.assertEqual(raster_quality(str(path))['status'], 'review_required')

    def test_real_reprojection_passes_and_zero_written_bug_is_detected(self):
        with rasterio.open(self.source) as source:
            transform, width, height = calculate_default_transform(source.crs, 'EPSG:32648', source.width, source.height, *source.bounds)
            good = self.folder / 'good.tif'
            profile = dict(self.profile, crs='EPSG:32648', transform=transform, width=width, height=height, nodata=-9999)
            with rasterio.open(good, 'w', **profile) as target:
                reproject(rasterio.band(source, 1), rasterio.band(target, 1), resampling=Resampling.nearest)
        result = raster_quality(str(good), {'wkid': 32648}, str(self.source), 'near')
        self.assertEqual(result['status'], 'passed', result)
        self.assertGreater(result['details']['sample']['tested'], 40)
        self.assertEqual(result['details']['sample']['mismatches'], 0)
        bad = self.folder / 'bad.tif'
        with rasterio.open(bad, 'w', **profile) as target:
            target.write(np.zeros((height,width), dtype='float32'), 1)
        rejected = raster_quality(str(bad), {'wkid': 32648}, str(self.source), 'near')
        self.assertEqual(rejected['status'], 'failed')
        self.assertGreater(rejected['details']['sample']['mismatches'], 40)

    def test_mask_nan_and_requested_range_are_checked(self):
        path = self.folder / 'masked.tif'
        values = self.values.copy(); values[0,0] = np.nan
        self.write(path, values)
        with rasterio.open(path, 'r+') as target:
            mask = np.full((20,20), 255, dtype='uint8'); mask[1,1] = 0; target.write_mask(mask)
        result = raster_quality(str(path), {'maximum': 300, 'minValidPixels': 399})
        self.assertEqual(result['status'], 'failed')
        self.assertEqual(result['details']['bands'][0]['validPixels'], 398)

    def test_interpolated_values_are_recomputed_and_unknown_method_is_not_a_false_pass(self):
        result = raster_quality(str(self.source), {}, str(self.source), 'bilinear')
        self.assertEqual(result['status'], 'passed')
        self.assertGreater(result['details']['sample']['tested'], 10)
        unknown = raster_quality(str(self.source), {}, str(self.source), 'unsupported')
        self.assertEqual(unknown['status'], 'review_required')
        self.assertTrue(any(item['name'] == 'value_sampling' and item['status'] == 'unsupported' for item in unknown['checks']))


if __name__ == '__main__':
    if len(sys.argv) == 3 and sys.argv[1] == '--fixture':
        folder = Path(sys.argv[2]); folder.mkdir(parents=True, exist_ok=True)
        with rasterio.open(folder / 'source_4326.tif', 'w', driver='GTiff', width=20, height=20, count=1,
                           dtype='float32', crs='EPSG:4326', transform=from_origin(104, 31, .01, .01)) as target:
            target.write(np.arange(400, dtype='float32').reshape(20,20), 1)
        print(json.dumps(dict(source=str(folder / 'source_4326.tif'))))
    else:
        unittest.main()
