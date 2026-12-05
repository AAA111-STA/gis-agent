# -*- coding: utf-8 -*-
from __future__ import print_function
import os,sys,json,time,math

def run(workspace,platform):
    import arcpy,numpy as np
    sys.path.insert(0,platform)
    import gp_worker
    from dataset_quality import arcpy_quality
    if not os.path.isdir(workspace):os.makedirs(workspace)
    base=json.load(open(os.path.join(os.path.dirname(workspace),'host-suite','formal_report.json')))
    f=base['fixtures'];report={'cases':[],'transport':'ArcMap host / actual shipped run_arcpy functions','started':time.time()}
    env=dict((n,getattr(arcpy.env,n)) for n in ['workspace','scratchWorkspace','extent','snapRaster','cellSize','outputCoordinateSystem','overwriteOutput'])
    def save():
        report['summary']=dict(total=len(report['cases']),passed=sum(c['status']=='passed' for c in report['cases']),failed=sum(c['status']=='failed' for c in report['cases']))
        with open(os.path.join(workspace,'report.json'),'w') as h:json.dump(report,h,ensure_ascii=True,indent=2)
    def check(label,okay,**facts):
        record=dict(case=label,status='passed' if bool(okay) else 'failed');record.update(facts);report['cases'].append(record);save()
    def tool(name,params,expected=None,environment=None):
        try:
            result=gp_worker.run_arcpy(dict(tool=name,parameters=params,overwrite=False,environments=environment or {}))
            check(name,True,parameters=params,outputs=[o['value'] for o in result['outputs']])
            if expected:
                path=next(o['value'] for o in result['outputs'] if o.get('dataset'))
                validation=arcpy_quality(path,expected,False)
                check(name+' output constraints',validation['status']=='passed',validation=validation)
            return result
        except Exception as e:check(name,False,error=gp_worker.safe_text(e),parameters=params);return None
    try:
        arcpy.env.workspace=workspace;arcpy.env.scratchWorkspace=workspace;arcpy.env.extent=None;arcpy.env.snapRaster=None
        # Complete coverage of the 23 installed Analysis toolbox tools.
        p=f['points_utm'];a=f['parcels_a'];b=f['parcels_b']
        tool('CreateThiessenPolygons_analysis',[p,os.path.join(workspace,'thiessen.shp'),'ALL'],{'count':4})
        tool('Frequency_analysis',[p,os.path.join(workspace,'frequency.dbf'),'CODE'],{'count':4})
        tool('GenerateNearTable_analysis',[p,p,os.path.join(workspace,'near_all.dbf'),'20000 Meters','NO_LOCATION','NO_ANGLE','ALL',0,'PLANAR'],{'count':12})
        tool('PointDistance_analysis',[p,p,os.path.join(workspace,'point_distance.dbf'),'20000 Meters'],{'count':12})
        tool('MultipleRingBuffer_analysis',[p,os.path.join(workspace,'rings.shp'),[100,200],'Meters','distance','ALL','FULL'],{'count':2})
        tool('GraphicBuffer_analysis',[p,os.path.join(workspace,'graphic.shp'),'100 Meters'],{'count':4})
        tool('PolygonNeighbors_analysis',[a,os.path.join(workspace,'neighbors.dbf')],{'count':0})
        split=os.path.join(workspace,'split');os.makedirs(split)
        tool('Split_analysis',[a,b,'CLASS',split])
        files=[os.path.join(split,n) for n in os.listdir(split) if n.endswith('.shp')]
        check('Split creates actual output',len(files)==1,outputs=files)
        byattr=os.path.join(workspace,'by_attributes');os.makedirs(byattr)
        tool('SplitByAttributes_analysis',[p,byattr,'CODE'])
        files=[os.path.join(byattr,n) for n in os.listdir(byattr) if n.endswith('.dbf') or n.endswith('.shp')]
        files=[n for n in files if n.endswith('.shp')]
        check('SplitByAttributes partitions records',len(files)==4 and sum(int(arcpy.GetCount_management(n).getOutput(0)) for n in files)==4,outputs=files)
        tool('TableSelect_analysis',[p,os.path.join(workspace,'table_select.dbf'),'CODE >= 2'],{'count':2})
        tab=os.path.join(workspace,'tabulate.dbf')
        if tool('TabulateIntersection_analysis',[a,'CLASS',b,tab,'CLASS']):
            fields=[field.name for field in arcpy.ListFields(tab)]
            area=next(name for name in fields if name.upper()=='AREA')
            with arcpy.da.SearchCursor(tab,[area]) as cur:actual=sum(row[0] for row in cur)
            wanted=f['expected_intersection_area'];check('TabulateIntersection independent rectangle area',abs(actual-wanted)/wanted<1e-6,observed=actual,expected=wanted)
        # 36-point gradient with independent numerical references for Moran I, OLS and interpolation.
        points=os.path.join(workspace,'stats_grid.shp')
        arcpy.CreateFeatureclass_management(workspace,'stats_grid.shp','POINT',spatial_reference=arcpy.SpatialReference(32651))
        for field,kind in [('UID','LONG'),('VAL','DOUBLE'),('X1','DOUBLE'),('X2','DOUBLE'),('Y','DOUBLE')]:arcpy.AddField_management(points,field,kind)
        coords=[];values=[];design=[];response=[]
        with arcpy.da.InsertCursor(points,['SHAPE@XY','UID','VAL','X1','X2','Y']) as cur:
            for row in range(6):
                for col in range(6):
                    xy=(350000+col*100,3450000+row*100);uid=row*6+col+1;value=10+col+row*6
                    x1=col+.3*(row%2);x2=row+.1*(col%3);y=7+2*x1-3*x2+.2*((row+col)%3-1)
                    cur.insertRow([xy,uid,value,x1,x2,y]);coords.append(xy);values.append(value);design.append([1,x1,x2]);response.append(y)
        moran=tool('SpatialAutocorrelation_stats',[points,'VAL','NO_REPORT','INVERSE_DISTANCE','EUCLIDEAN_DISTANCE','ROW',250])
        if moran:
            xy=np.array(coords,dtype=float);distance=np.sqrt(((xy[:,None,:]-xy[None,:,:])**2).sum(axis=2));w=np.zeros(distance.shape);valid=(distance>0)&(distance<=250);w[valid]=1/distance[valid];w/=w.sum(axis=1)[:,None]
            z=np.array(values)-np.mean(values);wanted=len(z)/w.sum()*(w*np.outer(z,z)).sum()/(z*z).sum();observed=float(moran['outputs'][0]['value'])
            check('Moran I independent weight-matrix oracle',abs(observed-wanted)<1e-6,observed=observed,expected=float(wanted))
        for name in ['HotSpots_stats','ClustersOutliers_stats']:
            out=os.path.join(workspace,name+'.shp')
            if tool(name,[points,'VAL',out,'INVERSE_DISTANCE','EUCLIDEAN_DISTANCE','ROW',250],{'count':36}):
                fields=[x.name for x in arcpy.ListFields(out)];prob=next(n for n in fields if 'pvalue' in n.lower());zs=next(n for n in fields if 'zscore' in n.lower())
                with arcpy.da.SearchCursor(out,[prob,zs]) as cur:rows=list(cur)
                check(name+' finite probabilities and scores',all(0<=r[0]<=1 and not math.isnan(r[1]) and not math.isinf(r[1]) for r in rows),records=len(rows))
        tool('AverageNearestNeighbor_stats',[points,'EUCLIDEAN_DISTANCE','NO_REPORT'])
        tool('HighLowClustering_stats',[points,'VAL','NO_REPORT','INVERSE_DISTANCE','EUCLIDEAN_DISTANCE','ROW',250])
        out=os.path.join(workspace,'ellipse.shp');tool('DirectionalDistribution_stats',[points,out,'1_STANDARD_DEVIATION'],{'count':1})
        tool('CentralFeature_stats',[points,os.path.join(workspace,'central.shp')],{'minCount':1,'maxCount':4})
        out=os.path.join(workspace,'ols.shp');coeff=os.path.join(workspace,'coeff.dbf')
        if tool('OrdinaryLeastSquares_stats',[points,'UID',out,'Y','X1;X2',coeff],{'count':36}):
            fields=[x.name for x in arcpy.ListFields(coeff)];cf=next(n for n in fields if n.lower().startswith('coef'));vf=next(n for n in fields if n.lower().startswith('var'))
            with arcpy.da.SearchCursor(coeff,[vf,cf]) as cur:actual=dict((str(r[0]).upper(),float(r[1])) for r in cur)
            wanted=np.linalg.lstsq(np.array(design),np.array(response),rcond=-1)[0];ordered=[actual.get('INTERCEPT'),actual.get('X1'),actual.get('X2')]
            check('OLS independent least-squares coefficients',all(v is not None for v in ordered) and np.allclose(ordered,wanted,atol=1e-4,rtol=1e-4),observed=ordered,expected=wanted.tolist())
        weights=os.path.join(workspace,'weights.swm')
        tool('GenerateSpatialWeightsMatrix_stats',[points,'UID',weights,'INVERSE_DISTANCE','EUCLIDEAN',1,250])
        tool('ConvertSpatialWeightsMatrixtoTable_stats',[weights,os.path.join(workspace,'weights.dbf')])
        # Cross-validation partition must preserve every feature without duplication.
        train=os.path.join(workspace,'train.shp');test=os.path.join(workspace,'test.shp')
        if tool('SubsetFeatures_ga',[points,train,test,50,'PERCENTAGE_OF_INPUT']):
            with arcpy.da.SearchCursor(train,['UID']) as cur:training=set(r[0] for r in cur)
            with arcpy.da.SearchCursor(test,['UID']) as cur:testing=set(r[0] for r in cur)
            check('GA training/test partition conservation',len(training)==18 and len(testing)==18 and not(training&testing) and len(training|testing)==36)
        # A first-order polynomial must reproduce a known planar trend at every output cell.
        poly=os.path.join(workspace,'trend.tif')
        if tool('GlobalPolynomialInterpolation_ga',[points,'VAL','#',poly,100,1]):
            raster=arcpy.Raster(poly);array=arcpy.RasterToNumPyArray(raster);height,width=array.shape
            yy=raster.extent.YMax-(np.arange(height)+.5)*raster.meanCellHeight;xx=raster.extent.XMin+(np.arange(width)+.5)*raster.meanCellWidth
            wanted=10+(xx[None,:]-350000)/100+6*(yy[:,None]-3450000)/100
            check('GA polynomial independent plane oracle',np.allclose(array,wanted,atol=1e-3,rtol=1e-4),maximumError=float(np.max(np.abs(array-wanted))))
        idw=os.path.join(workspace,'idw.tif')
        if tool('Idw_sa',[points,'VAL',idw,100,2,'VARIABLE 12'],environment={'extent':'349950 3449950 350550 3450550'}):
            actual=arcpy.RasterToNumPyArray(idw);wanted=np.flipud(np.array(values).reshape(6,6));check('IDW interpolates coincident sample centers',actual.shape==wanted.shape and np.allclose(actual,wanted,atol=1e-4),shape=list(actual.shape))
    except Exception as e:
        import traceback;check('extended formal infrastructure',False,error=gp_worker.safe_text(e),trace=traceback.format_exc()[-1800:])
    finally:
        for name,value in env.items():setattr(arcpy.env,name,value)
        report['finished']=time.time();save()
    return json.dumps(report['summary'])