# -*- coding: utf-8 -*-
"""Synthetic cross-toolbox operations and independent complete raster-array oracles."""
from __future__ import print_function
import os,sys,json,time,math

def run(workspace,platform):
    import arcpy,numpy as np
    sys.path.insert(0,platform)
    import gp_worker
    from dataset_quality import arcpy_quality
    if not os.path.isdir(workspace):os.makedirs(workspace)
    base=json.load(open(os.path.join(os.path.dirname(workspace),'host-suite','formal_report.json')));f=base['fixtures']
    report=dict(cases=[],transport='actual shipped worker functions in initialized ArcMap host',started=time.time())
    env=dict((n,getattr(arcpy.env,n)) for n in ['workspace','scratchWorkspace','extent','snapRaster','cellSize','outputCoordinateSystem','overwriteOutput'])
    def save():
        report['summary']=dict(total=len(report['cases']),passed=sum(c['status']=='passed' for c in report['cases']),failed=sum(c['status']=='failed' for c in report['cases']))
        with open(os.path.join(workspace,'report.json'),'w') as h:json.dump(report,h,indent=2)
    def check(label,okay,**facts):
        value=dict(case=label,status='passed' if bool(okay) else 'failed');value.update(facts);report['cases'].append(value);save()
    def gp(name,parameters,expected=None):
        try:
            value=gp_worker.run_arcpy(dict(tool=name,parameters=parameters,overwrite=False));check(name,True,parameters=parameters,outputs=[o['value'] for o in value['outputs']])
            if expected:
                path=next(o['value'] for o in value['outputs'] if o.get('dataset'));validation=arcpy_quality(path,expected,False)
                check(name+' constraints',validation['status']=='passed',validation=validation)
            return value
        except Exception as e:check(name,False,parameters=parameters,error=gp_worker.safe_text(e));return None
    try:
        arcpy.env.workspace=workspace;arcpy.env.scratchWorkspace=workspace;arcpy.env.extent=None;arcpy.env.snapRaster=None;arcpy.env.outputCoordinateSystem=None
        # Float source avoids ArcGIS integer division and fixes all array dimensions explicitly.
        source=os.path.join(workspace,'float_source.tif');array=(np.arange(1,65).reshape(8,8)/128.0).astype('float32')
        raster=arcpy.NumPyArrayToRaster(array,arcpy.Point(350000,3450000),100,100,-9999);raster.save(source);arcpy.DefineProjection_management(source,arcpy.SpatialReference(32651))
        unary=[('Sin',np.sin),('Cos',np.cos),('Tan',np.tan),('ASin',np.arcsin),('ACos',np.arccos),('ATan',np.arctan),
               ('SinH',np.sinh),('CosH',np.cosh),('TanH',np.tanh),('ASinH',np.arcsinh),('ATanH',np.arctanh),
               ('Ln',np.log),('Log10',np.log10),('Log2',np.log2),('Exp',np.exp),('Exp10',lambda a:10.0**a),('Exp2',lambda a:2.0**a),
               ('Square',np.square),('SquareRoot',np.sqrt),('Negate',np.negative),('RoundUp',np.ceil),('RoundDown',np.floor),
               ('IsNull',lambda a:np.zeros(a.shape)),('BooleanNot',lambda a:np.zeros(a.shape))]
        for name,oracle in unary:
            out=os.path.join(workspace,name+'.tif')
            if gp(name+'_sa',[source,out]):
                actual=arcpy.RasterToNumPyArray(out);wanted=oracle(array)
                check(name+' all-cell independent oracle',actual.shape==array.shape and np.allclose(actual,wanted,rtol=2e-5,atol=1e-6),maximumError=float(np.max(np.abs(actual-wanted))))
        binary=[('Plus',lambda a:a+.25),('Minus',lambda a:a-.25),('Times',lambda a:a*.25),('Divide',lambda a:a/.25),('Power',lambda a:a**.25),
                ('GreaterThan',lambda a:a>.25),('GreaterThanEqual',lambda a:a>=.25),('LessThan',lambda a:a<.25),('LessThanEqual',lambda a:a<=.25),
                ('EqualTo',lambda a:a==.25),('NotEqual',lambda a:a!=.25),('BooleanAnd',lambda a:np.ones(a.shape)),('BooleanOr',lambda a:np.ones(a.shape)),('BooleanXOr',lambda a:np.zeros(a.shape))]
        for name,oracle in binary:
            out=os.path.join(workspace,name+'.tif')
            if gp(name+'_sa',[source,.25,out]):
                actual=arcpy.RasterToNumPyArray(out);wanted=oracle(array)
                check(name+' all-cell independent oracle',actual.shape==array.shape and np.allclose(actual,wanted,rtol=2e-5,atol=1e-6))
        dem=f['dem'];a=f['parcels_a'];points=f['points_utm'];grid=os.path.join(os.path.dirname(workspace),'host-extra','stats_grid.shp')
        for name,parameters in [('RasterDomain_3d',[dem,os.path.join(workspace,'domain.shp'),'POLYGON']),
            ('InterpolateShape_3d',[dem,os.path.join(os.path.dirname(workspace),'host-extra','stats_grid.shp'),os.path.join(workspace,'surface_points.shp')]),
            ('SurfaceVolume_3d',[dem,os.path.join(workspace,'volume.txt'),'ABOVE',0,1])]:gp(name,parameters)
        text=os.path.join(workspace,'volume.txt')
        if os.path.isfile(text):
            lines=open(text).read().splitlines();check('3D volume report contains positive volume',len(lines)>1 and float(lines[-1].split(',')[-1])>0)
        simplified=os.path.join(workspace,'simple.shp');gp('SimplifyPolygon_cartography',[a,simplified,'POINT_REMOVE','10 Meters','0 SquareMeters','RESOLVE_ERRORS','NO_KEEP'],{'count':1})
        gp('SmoothPolygon_cartography',[a,os.path.join(workspace,'smooth.shp'),'PAEK','50 Meters'],{'count':1})
        gp('AggregatePoints_cartography',[grid,os.path.join(workspace,'aggregate.shp'),'150 Meters'],{'count':1})
        jsonfile=os.path.join(workspace,'features.json');gp('FeaturesToJSON_conversion',[points,jsonfile,'FORMATTED'])
        gp('JSONToFeatures_conversion',[jsonfile,os.path.join(workspace,'json_points.shp')],{'count':4})
        gp('FeatureClassToFeatureClass_conversion',[points,workspace,'converted.shp'],{'count':4})
        gp('TableToTable_conversion',[points,workspace,'converted.dbf'],{'count':4})
        ascii=os.path.join(workspace,'dem.asc');gp('RasterToASCII_conversion',[dem,ascii]);back=os.path.join(workspace,'ascii_dem.tif')
        if gp('ASCIIToRaster_conversion',[ascii,back,'INTEGER']):check('ASCII roundtrip actual pixels',np.array_equal(arcpy.RasterToNumPyArray(dem),arcpy.RasterToNumPyArray(back)))
        fish=os.path.join(workspace,'fishnet.shp')
        gp('CreateFishnet_management',[fish,'350000 3450000','350000 3450100',100,100,3,4,'#','NO_LABELS','#','POLYGON'],{'count':12})
        gp('CreateRandomPoints_management',[workspace,'random_points.shp',fish,'#',20],{'count':240})
        netcdf=os.path.join(workspace,'dem.nc')
        gp('RasterToNetCDF_md',[dem,netcdf,'height','meter','x','y','band'])
        if gp('MakeNetCDFRasterLayer_md',[netcdf,'height','x','y','qa_netcdf_layer']):
            check('NetCDF roundtrip actual pixels',np.array_equal(arcpy.RasterToNumPyArray(dem),arcpy.RasterToNumPyArray('qa_netcdf_layer')))
            arcpy.Delete_management('qa_netcdf_layer')
        # Linear referencing uses a measured synthetic line; events must retain input positions.
        line=os.path.join(workspace,'road.shp');arcpy.CreateFeatureclass_management(workspace,'road.shp','POLYLINE',spatial_reference=arcpy.SpatialReference(32651));arcpy.AddField_management(line,'RID','LONG')
        with arcpy.da.InsertCursor(line,['SHAPE@','RID']) as cur:cur.insertRow([arcpy.Polyline(arcpy.Array([arcpy.Point(350000,3450000),arcpy.Point(350500,3450000)]),arcpy.SpatialReference(32651)),1])
        route=os.path.join(workspace,'route.shp');gp('CreateRoutes_lr',[line,'RID',route,'LENGTH'],{'count':1})
        events=os.path.join(workspace,'events.dbf');gp('LocateFeaturesAlongRoutes_lr',[grid,route,'RID','1 Meters',events,'RID POINT MEAS'],{'count':6})
        if gp('MakeRouteEventLayer_lr',[route,'RID',events,'RID POINT MEAS','qa_route_events']):
            with arcpy.da.SearchCursor('qa_route_events',['SHAPE@XY']) as cur:xy=sorted(row[0] for row in cur)
            wanted=[(350000.0+i*100,3450000.0) for i in range(6)];check('LR events independent coordinates',np.allclose(xy,wanted,atol=1e-6));arcpy.Delete_management('qa_route_events')
        dense=os.path.join(workspace,'densified.shp');gp('CopyFeatures_management',[line,dense],{'count':1});gp('Densify_edit',[dense,'DISTANCE','50 Meters'])
        with arcpy.da.SearchCursor(dense,['SHAPE@']) as cur:count=next(cur)[0].pointCount
        check('Densify actual vertex count',count==11,observed=count)
        gp('Generalize_edit',[dense,'20 Meters'])
        with arcpy.da.SearchCursor(dense,['SHAPE@']) as cur:count=next(cur)[0].pointCount
        check('Generalize retains endpoints',count==2,observed=count)
    except Exception as error:
        import traceback;check('cross-family infrastructure',False,error=gp_worker.safe_text(error),trace=traceback.format_exc()[-1800:])
    finally:
        for name,value in env.items():setattr(arcpy.env,name,value)
        report['finished']=time.time();save()
    return json.dumps(report['summary'])
