# -*- coding: utf-8 -*-
"""Synthetic formal tests inside ArcMap's initialized GP host; never use research files."""
from __future__ import print_function
import os,sys,json,time,hashlib,math


def run(workspace, platform, portable_python):
    import arcpy
    if not os.path.isdir(workspace): os.makedirs(workspace)
    old_env = dict((name, getattr(arcpy.env, name)) for name in ('workspace','scratchWorkspace','extent','snapRaster','cellSize','outputCoordinateSystem','overwriteOutput'))
    old_gdal = os.environ.get('GIS_SANDBOX_GDAL_PYTHON')
    os.environ['GIS_SANDBOX_GDAL_PYTHON'] = portable_python
    sys.path.insert(0, os.path.join(platform,'sandbox')); sys.path.insert(0,platform)
    import sandbox_test as suite
    import gp_worker
    import numpy as np
    report=dict(workspace=workspace,worker=gp_worker.__file__,transport='actual shipped worker functions in ArcMap GP host, portable engine subprocess for GDAL',cases=[],started=time.time())
    report['workerSha256']=hashlib.sha256(open(gp_worker.__file__.replace('.pyc','.py'),'rb').read()).hexdigest()
    save_path=os.path.join(workspace,'formal_report.json')
    original_record=suite.record
    original_worker=suite.run_worker
    def record(destination,label,status,**extra):
        case=original_record(destination,label,status,**extra)
        with open(save_path,'w') as handle:json.dump(suite.sanitize(destination),handle,ensure_ascii=True,indent=2)
        return case
    def worker(request,folder,python=None):
        if request.get('engine')=='gdal':return original_worker(request,folder,portable_python)
        try:return gp_worker.run_arcpy(request)
        except Exception as error:return dict(error=gp_worker.safe_text(error))
    suite.record=record;suite.run_worker=worker
    fixtures=None
    try:
        arcpy.env.workspace=workspace;arcpy.env.scratchWorkspace=workspace;arcpy.env.extent=None;arcpy.env.overwriteOutput=False
        fixtures=suite.make_fixtures(workspace)
        record(report,'Synthetic fixtures','passed')
        suite.raster_cases(report,workspace,fixtures)
        suite.vector_cases(report,workspace,fixtures)
        suite.engine_cases(report,workspace,fixtures)
        # Extend raster analysis beyond the original suite.
        land=fixtures['landcover'];dem=fixtures['dem'];points=fixtures['points_utm'];a=fixtures['parcels_a'];b=fixtures['parcels_b']
        extra=[
            ('SetNull_sa',[land,land,'VALUE <= 4'],dict(allowedValues=[5,6,7,8],validPixels=32)),
            ('Minus_sa',[land,1],dict(minimum=0,maximum=7,validPixels=64)),
            ('Times_sa',[land,2],dict(minimum=2,maximum=16,validPixels=64)),
            ('Divide_sa',[land,2],dict(minimum=0,maximum=4,validPixels=64)),
            ('Float_sa',[land],dict(minimum=1,maximum=8,validPixels=64)),
            ('Int_sa',[land],dict(minimum=1,maximum=8,validPixels=64)),
            ('Abs_sa',[dem],dict(minimum=0,maximum=150,wkid=32651)),
            ('Fill_sa',[dem],dict(minimum=0,maximum=150,wkid=32651)),
            ('Hillshade_sa',[dem],dict(minimum=0,maximum=255,wkid=32651)),
            ('RegionGroup_sa',[land],dict(minimum=1,maximum=8,validPixels=64)),
        ]
        for tool,parameters,expected in extra:
            out=os.path.join(workspace,'extra_'+tool+'.tif')
            # SetNull's output is parameter 3; other listed tools put output last.
            values=parameters[:2]+[out]+parameters[2:] if tool=='SetNull_sa' else parameters+[out]
            if suite.run_tool(report,workspace,'extended '+tool,dict(engine='arcpy',tool=tool,parameters=values)):
                suite.validate(report,workspace,'numeric '+tool,out,expected)
                if tool in ('Minus_sa','Times_sa','Divide_sa','Float_sa','Int_sa'):
                    original=arcpy.RasterToNumPyArray(land);actual=arcpy.RasterToNumPyArray(out)
                    wanted={'Minus_sa':original-1,'Times_sa':original*2,'Divide_sa':original//2,'Float_sa':original.astype('float32'),'Int_sa':original.astype('int32')}[tool]
                    suite.assert_true(report,'all cells '+tool,np.array_equal(actual,wanted))
        direction=os.path.join(workspace,'extra_flow_direction.tif')
        if suite.run_tool(report,workspace,'hydrology FlowDirection',dict(engine='arcpy',tool='FlowDirection_sa',parameters=[dem,direction,'NORMAL'])):
            suite.validate(report,workspace,'hydrology direction codes',direction,dict(allowedValues=[1,2,4,8,16,32,64,128],minValidPixels=196))
            accumulation=os.path.join(workspace,'extra_flow_accumulation.tif')
            if suite.run_tool(report,workspace,'hydrology FlowAccumulation',dict(engine='arcpy',tool='FlowAccumulation_sa',parameters=[direction,accumulation,'#','FLOAT'])):
                suite.validate(report,workspace,'hydrology accumulation range',accumulation,dict(minimum=0,maximum=255,minValidPixels=196))
        # Additional vector overlays, geometry conversion, proximity and descriptive statistics.
        vectors=[('SymDiff_analysis',[a,b],1),('Identity_analysis',[points,a],4),('Update_analysis',[a,b],2),
                 ('FeatureVerticesToPoints_management',[a],5),('FeatureToLine_management',[a],1),
                 ('CollectEvents_stats',[points],4),('MeanCenter_stats',[points],1),('MedianCenter_stats',[points],1),('StandardDistance_stats',[points],1)]
        for tool,inputs,count in vectors:
            out=os.path.join(workspace,'extra_'+tool+'.shp')
            if suite.run_tool(report,workspace,'extended '+tool,dict(engine='arcpy',tool=tool,parameters=inputs+[out])):
                suite.validate(report,workspace,'count '+tool,out,dict(count=count))
        table=os.path.join(workspace,'extra_summary.dbf')
        if suite.run_tool(report,workspace,'SummaryStatistics_analysis',dict(engine='arcpy',tool='Statistics_analysis',parameters=[points,table,'CODE SUM;CODE MIN;CODE MAX'])):
            with arcpy.da.SearchCursor(table,['SUM_CODE','MIN_CODE','MAX_CODE']) as cursor: values=list(cursor)
            suite.assert_true(report,'independent sum min max',values==[(6,0,3)],observed=values)
        # Scientific mapping validation, including a deliberately incorrect but histogram-identical result.
        out=os.path.join(workspace,'mapping_verified.tif')
        result,error=suite.tool_call(workspace,dict(engine='arcpy',tool='Reclassify_sa',parameters=[land,'Value',{'__gpType':'remap_value','rows':[[7,6],[8,6]]},out,'DATA']))
        if error:record(report,'mapping full-pixel execution','failed',error=error)
        else:
            from dataset_quality import arcpy_quality
            correct=arcpy_quality(out,{'mapping':{'from':[7,8],'to':6}},False,land)
            suite.assert_true(report,'all-pixel mapping and NoData',correct['status']=='passed',validation=correct)
        report['fixtures']=fixtures
    except Exception as error:
        import traceback
        record(report,'formal infrastructure','failed',error=gp_worker.safe_text(error),trace=traceback.format_exc()[-2000:])
    finally:
        suite.record=original_record;suite.run_worker=original_worker
        for name,value in old_env.items():setattr(arcpy.env,name,value)
        if old_gdal is None:os.environ.pop('GIS_SANDBOX_GDAL_PYTHON',None)
        else:os.environ['GIS_SANDBOX_GDAL_PYTHON']=old_gdal
        counts=dict(total=len(report['cases']),passed=sum(c['status']=='passed' for c in report['cases']),failed=sum(c['status']=='failed' for c in report['cases']),skipped=sum(c['status']=='skipped' for c in report['cases']))
        report['summary']=counts;report['finished']=time.time()
        with open(save_path,'w') as handle:json.dump(suite.sanitize(report),handle,ensure_ascii=True,indent=2)
    return json.dumps(report['summary'])
