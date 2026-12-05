"""Real pixel regressions for reclassification; only temporary synthetic TIFFs."""
import sys, tempfile, unittest
from pathlib import Path
import numpy as np
import rasterio
from rasterio.transform import from_origin
sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from dataset_quality import raster_quality, value_domain, value_checks

class MappingRegression(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory(prefix='monster-mapping-')
        self.root=Path(self.temp.name)
        self.profile=dict(driver='GTiff',height=2,width=4,count=1,dtype='int16',crs='EPSG:4326',transform=from_origin(104,31,.01,.01),nodata=-9999)
        self.source=self.write('source.tif',[[7,8,1,2],[1,2,-9999,7]])
    def tearDown(self): self.temp.cleanup()
    def write(self,name,values,**changes):
        p=self.root/name
        with rasterio.open(p,'w',**dict(self.profile,**changes)) as dst:dst.write(np.array(values,dtype='int16'),1)
        return str(p)
    def check_output(self,values,mapping=None,**changes):
        return raster_quality(self.write('output.tif',values,**changes),{'mapping':mapping or {'from':[1,2,7,8],'to':[1,2,6,6]}},self.source)
    def test_identity_mappings_and_nodata_pass(self):
        r=self.check_output([[6,6,1,2],[1,2,-9999,6]])
        self.assertEqual(r['status'],'passed',r)
        self.assertEqual(next(x for x in r['checks'] if x['name']=='reclass_mapping_cells')['observed']['tested'],8)
    def test_wrong_positions_with_identical_histogram_fail(self):
        r=self.check_output([[1,6,6,2],[1,2,-9999,6]])
        self.assertEqual(r['status'],'failed',r)
    def test_changed_nodata_fails(self):
        self.assertEqual(self.check_output([[6,6,1,2],[1,2,1,6]])['status'],'failed')
    def test_shifted_grid_fails(self):
        self.assertEqual(self.check_output([[6,6,1,2],[1,2,-9999,6]],transform=from_origin(105,31,.01,.01))['status'],'failed')
    def test_unmapped_nodata_policy(self):
        self.assertEqual(self.check_output([[6,6,-9999,-9999],[-9999,-9999,-9999,6]],{'from':[7,8],'to':6,'unmapped':'NODATA'})['status'],'passed')
    def test_absent_source_category_does_not_require_new_target(self):
        self.source=self.write('only.tif',[[1,2,1,2],[1,2,-9999,1]])
        self.assertEqual(self.check_output([[1,2,1,2],[1,2,-9999,1]],{'from':[7,8],'to':6})['status'],'passed')
    def test_missing_reference_requires_review(self):
        r=raster_quality(self.source,{'mapping':{'from':[7,8],'to':6}})
        self.assertNotEqual(r['status'],'passed')
    def test_scalar_and_cyclic_mapping_domain(self):
        f,p,a=value_domain({'mapping':{'from':[1,2],'to':[2,1]}})
        self.assertFalse(any(x['status']=='failed' for x in value_checks('test_',set([1,2]),f,p,a)))

if __name__=='__main__': unittest.main()