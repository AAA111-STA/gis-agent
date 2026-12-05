"""Real numeric and raster fixtures for the editable figure workbench; no user GIS data."""
import json
import math
from pathlib import Path
import sys
import unittest
import numpy as np
import rasterio
from rasterio.transform import from_origin
from scipy.stats import pearsonr, spearmanr

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from gis_analytics import run_analytics
from analytics_scientific import correlation_arrays, distribution_item
from analytics_export import export_figure

ROOT=Path(sys.argv[1]).resolve() if len(sys.argv)>1 else Path.cwd()/"chart-test-results"
ROOT.mkdir(parents=True,exist_ok=True)
CASES=[]


def raster(name, data, transform=None, crs="EPSG:32648", nodata=-9999):
    path=ROOT/name
    with rasterio.open(path,"w",driver="GTiff",width=data.shape[1],height=data.shape[0],count=1,dtype=str(data.dtype),crs=crs,transform=transform or from_origin(500000,3300000,30,30),nodata=nodata) as ds:
        ds.write(data,1)
    return path


class WorkbenchTests(unittest.TestCase):
    def test_pairwise_ties_missing_and_constants(self):
        values=np.array([[1,1,9],[2,2,9],[2,np.nan,9],[4,3,9],[5,3,9],[np.inf,4,9]])
        pr,sr,n=correlation_arrays(values)
        ok=np.isfinite(values[:,0])&np.isfinite(values[:,1])
        self.assertAlmostEqual(pr[0][1],pearsonr(values[ok,0],values[ok,1]).statistic,places=13)
        self.assertAlmostEqual(sr[0][1],spearmanr(values[ok,0],values[ok,1]).statistic,places=13)
        self.assertEqual(n[0][1],4);self.assertIsNone(pr[0][2]);self.assertIsNone(sr[2][2]);self.assertEqual(pr[0][1],pr[1][0])
        json.dumps([pr,sr,n],allow_nan=False)

    def test_grouped_violin_reference_stats(self):
        data=[1.,2.,3.,4.,100.]
        item=distribution_item(data,"observed")
        self.assertEqual(item['median'],3);self.assertEqual(item['mean'],22);self.assertEqual(item['whiskerHigh'],4)
        self.assertEqual(item['max'],100);self.assertEqual(item['outliers'],[100]);self.assertGreater(len(item['density']),50)
        self.assertLess(item['density'][0][0],item['min']);self.assertGreater(item['density'][-1][0],item['max'])
        self.assertLess(max(item['density'][0][1],item['density'][-1][1]),max(p[1] for p in item['density'])*.02)
        self.assertEqual(distribution_item([4.,4.,4.],"constant")['density'],[])
        rng=np.random.default_rng(22)
        records=[dict(group=group,method=method,value=float(v)) for group in ['组一','组二','组三'] for method in ['系列 A','系列 B'] for v in rng.normal(20 if method=='系列 A' else 23,5,80)]
        spec=run_analytics(dict(analysisType='distribution_compare',records=records,groupField='group',seriesField='method',valueField='value',title='验证数据的分布比较',unit='观测值'))['analyticsSpec']
        self.assertEqual(len(spec['charts'][0]['items']),6)
        (ROOT/'violin-spec.json').write_text(json.dumps(spec,ensure_ascii=False),encoding='utf-8')

    def test_matrix_dynamic_source_and_density_counts(self):
        rng=np.random.default_rng(221);records=[]
        for i in range(120):
            a=rng.normal();records.append({'elevation':a,'temperature':-a+.3*rng.normal(),'vegetation':a*a+.2*rng.normal(),'rainfall':rng.normal(),'constant':8,'_oid':i+1})
        spec=run_analytics(dict(analysisType='correlation_matrix',fields=['elevation','temperature','vegetation','rainfall','constant'],records=records,title='Observed environmental relationships'))['analyticsSpec']
        matrix=spec['charts'][0]
        self.assertEqual(len(matrix['labels']),5);self.assertLess(matrix['matrices']['pearson'][0][1],-.8);self.assertIsNone(matrix['matrices']['pearson'][0][4])
        self.assertEqual(sum(sum(row) for row in spec['pairCharts'][0]['density']['counts']),120)
        self.assertEqual(len(spec['pairCharts'][0]['points']),120)
        (ROOT/'correlation-spec.json').write_text(json.dumps(spec,ensure_ascii=False,allow_nan=False),encoding='utf-8')
        pair=run_analytics(dict(analysisType='spatial_regression',fields=['elevation','temperature'],records=records))['analyticsSpec']
        self.assertIn('density2d',[c['type'] for c in pair['charts']]);(ROOT/'pair-spec.json').write_text(json.dumps(pair,allow_nan=False),encoding='utf-8')

    def test_raster_semantics_and_actual_area(self):
        data=np.array([[1,1,2],[2,3,-9999]],dtype='int16');source=raster('classes.tif',data)
        result=run_analytics(dict(analysisType='raster_distribution',source=str(source),dataKind='categorical',classNames={'1':'A','2':'B','3':'C'}))
        self.assertEqual(result['validPixels'],5);self.assertEqual(result['invalidPixels'],1)
        rows=result['analyticsSpec']['table']['rows'];self.assertAlmostEqual(sum(r['value'] for r in rows),5*900/1e6,places=10);self.assertAlmostEqual(sum(r['sharePct'] for r in rows),100)
        self.assertEqual({r['category'] for r in rows},{'A','B','C'});self.assertNotIn('均值',[k['label'] for k in result['analyticsSpec']['kpis']])
        (ROOT/'categorical-spec.json').write_text(json.dumps(result['analyticsSpec'],ensure_ascii=False),encoding='utf-8')
        geographic=raster('geographic.tif',data,from_origin(106,30,.01,.01),'EPSG:4326')
        geo=run_analytics(dict(analysisType='raster_distribution',source=str(geographic),dataKind='categorical'))
        self.assertGreater(sum(r['value'] for r in geo['analyticsSpec']['table']['rows']),1)
        continuous=run_analytics(dict(analysisType='raster_distribution',source=str(source),dataKind='continuous'))
        self.assertAlmostEqual(continuous['mean'],1.8)
        self.assertEqual(len(continuous['analyticsSpec']['charts']),4)
        (ROOT/'continuous-spec.json').write_text(json.dumps(continuous['analyticsSpec'],ensure_ascii=False),encoding='utf-8')

    def test_raster_alignment_and_shared_masks(self):
        a=raster('a.tif',np.array([[1,2,3],[4,5,-9999]],dtype='float32'))
        b=raster('b.tif',np.array([[2,4,-9999],[8,10,12]],dtype='float32'))
        result=run_analytics(dict(analysisType='spatial_regression',rasterX=str(a),rasterY=str(b)))
        self.assertEqual(result['n'],4);self.assertAlmostEqual(result['r'],1);self.assertAlmostEqual(result['spearman'],1)
        shifted=raster('shift.tif',np.ones((2,3),dtype='float32'),from_origin(500015,3300000,30,30))
        with self.assertRaisesRegex(ValueError,'对齐'):
            run_analytics(dict(analysisType='spatial_regression',rasterX=str(a),rasterY=str(shifted)))

    def test_csv_source(self):
        path=ROOT/'measurements.csv';path.write_text('a,b,label\n1,8,x\n2,6,y\n3,4,z\n4,2,w\n',encoding='utf-8-sig')
        result=run_analytics(dict(analysisType='correlation_matrix',source=str(path)))
        self.assertEqual(result['n'],4);self.assertAlmostEqual(result['r'],-1);self.assertEqual(result['analyticsSpec']['availableFields'],['a','b'])

    def test_publication_export_dimensions_and_vector_fonts(self):
        from PIL import Image
        svg='<svg xmlns="http://www.w3.org/2000/svg" width="400" height="300" viewBox="0 0 400 300"><g transform="translate(20 10)"><rect x="0" y="0" width="380" height="280" fill="#ffffff"/><path d="M 10 210 C 70 190 110 70 190 50" fill="none" stroke="#4c72b0" stroke-width="2"/><text x="30" y="230" font-family="Arial" font-size="14">Observed response</text><text x="15" y="120" transform="rotate(-90 15 120)" font-family="Microsoft YaHei" font-size="12">实测数值</text></g></svg>'
        for fmt in ['pdf','png','tiff']:
            path=ROOT/('scene.'+fmt);result=export_figure(dict(svg=svg,output=str(path),format=fmt,widthMm=101.6,heightMm=76.2,dpi=300,plotCache=str(ROOT/'mpl-cache')))
            self.assertGreater(result['elements'],3)
            if fmt=='pdf':
                body=path.read_bytes();self.assertTrue(body.startswith(b'%PDF'));self.assertIn(b'/Font',body);self.assertNotIn(b'/Subtype /Image',body)
            else:
                with Image.open(path) as image:self.assertEqual(image.size,(1200,900));self.assertAlmostEqual(image.info['dpi'][0],300,delta=.1)
        with self.assertRaises(ValueError):export_figure(dict(svg='<!DOCTYPE a><svg/>',output=str(ROOT/'unsafe.pdf')))


if __name__=='__main__':
    unittest.main(argv=[sys.argv[0]],verbosity=2)
