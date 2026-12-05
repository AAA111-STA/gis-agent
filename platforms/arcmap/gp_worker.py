# -*- coding: utf-8 -*-
"""Execute one GIS operation outside ArcMap's UI process."""
from __future__ import print_function

import io
import json
import os
import sys
import traceback

if sys.version_info[0] == 2:
    try:
        reload(sys)
        sys.setdefaultencoding("utf-8")
    except Exception:
        pass

# Windows embeddable Python uses an isolated ._pth and omits the script folder.
# Load only this shipped module directory; do not depend on the user's PYTHONPATH.
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

try:
    text = unicode
except NameError:
    text = str


def safe_text(value):
    if isinstance(value, text):
        return value
    if isinstance(value, bytes):
        for encoding in ("utf-8", "mbcs"):
            try:
                return value.decode(encoding)
            except UnicodeDecodeError:
                pass
        return value.decode("utf-8", "replace")
    try:
        return text(value)
    except UnicodeDecodeError:
        return safe_text(str(value))


def remap_cell(value):
    """把重映射表单元格规范化为 RemapValue/RemapRange 可接受的数值或 NODATA 关键字。"""
    if isinstance(value, text) and value.strip().upper() == 'NODATA':
        return 'NODATA'
    try:
        number = float(value)
        return int(number) if number == int(number) else number
    except (TypeError, ValueError):
        return safe_text(value)


def write_progress(request, stage, percent, message):
    path = request.get("progressFile")
    if not path:
        return
    tmp = path + ".tmp"
    try:
        payload = json.dumps(dict(stage=stage, percent=percent, message=safe_text(message)), ensure_ascii=True)
        with io.open(tmp, "w", encoding="utf-8") as handle:
            handle.write(text(payload))
        if os.path.exists(path):
            os.remove(path)
        os.rename(tmp, path)
    except Exception:
        try:
            if os.path.exists(tmp):
                os.remove(tmp)
        except Exception:
            pass


EXTENSION_MAP = {
    "sa": "Spatial",
    "3d": "3D",
    "na": "Network",
    "ga": "GeoStats",
    "tracking": "Tracking",
    "schem": "Schematics",
    "arcscan": "ArcScan",
}


def required_extension(tool_name):
    if not tool_name or "_" not in tool_name:
        return None
    alias = tool_name.rsplit("_", 1)[-1].lower()
    return EXTENSION_MAP.get(alias)


def describe_dataset(arcpy, source):
    """ArcGIS 10.8 的 ArcPy 在进程内首次 Describe 含 unicode 路径的 shapefile 时会误判为 File，
    先调用一次 Exists 完成 shapefile 驱动预热，否则要素数/几何类型/坐标系全部拿不到（沙箱实测）。"""
    try:
        arcpy.Exists(source)
    except Exception:
        pass
    return arcpy.Describe(source)


def run_arcpy(request):
    import arcpy
    action = request.get('action')
    if action == 'validate':
        from dataset_quality import arcpy_quality
        arcpy.env.extent = None
        return arcpy_quality(request['source'], request.get('expected'), request.get('geometry', False), request.get('reference'))
    if action == 'health_geometry':
        return check_arcpy_health(arcpy, request)
    if action == 'repair_geometry':
        return repair_arcpy_geometry(arcpy, request)
    if action == 'extract_vector':
        return extract_arcpy_vector(arcpy, request)
    if action == 'land_use_intersect':
        return intersect_land_use(arcpy, request)
    if action == 'backup':
        return backup_arcpy_dataset(arcpy, request)
    if action == 'restore':
        return restore_arcpy_dataset(arcpy, request)

    def argument(value):
        if isinstance(value, dict) and "__gpType" in value:
            if value["__gpType"] == "remap_value":
                rows = value.get("rows") or []
                try:
                    from arcpy.sa import RemapValue, RemapRange
                    # 两列是值重分类，三列是区间重分类；用 SA 对象而非字符串，避免 remap 被静默当作恒等映射。
                    if rows and all(len(row) >= 3 for row in rows):
                        return RemapRange([[remap_cell(row[0]), remap_cell(row[1]), remap_cell(row[2])] for row in rows])
                    return RemapValue([[remap_cell(row[0]), remap_cell(row[1])] for row in rows])
                except Exception:
                    # 无 SA 扩展的环境回退到字符串 remap，保证至少不被静默当作恒等映射。
                    return ";".join(" ".join(safe_text(x) for x in row) for row in rows)
        if isinstance(value, dict) and "wkid" in value:
            return arcpy.SpatialReference(int(value["wkid"]))
        if value is None:
            return "#"
        return value

    write_progress(request, "prepare", 10, "正在初始化地理处理环境与检查扩展许可…")
    checked_extensions = []
    ext = required_extension(request.get("tool"))
    if ext:
        status = arcpy.CheckExtension(ext)
        if status == "Available":
            res = arcpy.CheckOutExtension(ext)
            if res == "CheckedOut":
                checked_extensions.append(ext)
        elif status != "AlreadyInitialized":
            raise RuntimeError(
                "工具 " + safe_text(request.get("tool")) + " 需要 ArcGIS 扩展模块 [" + ext + "]，当前许可状态：" + safe_text(status) + "。请在 ArcMap“自定义 → 扩展模块”中检查许可。"
            )

    try:
        toolbox = request.get("toolbox")
        if toolbox:
            arcpy.AddToolbox(toolbox)
        arcpy.env.overwriteOutput = bool(request.get("overwrite", False))
        environments = request.get('environments') or {}
        allowed = ('workspace', 'scratchWorkspace', 'outputCoordinateSystem', 'extent', 'cellSize',
                   'snapRaster', 'mask', 'geographicTransformations', 'parallelProcessingFactor')
        for key, value in environments.items():
            if key not in allowed:
                raise ValueError('Unsupported environment: ' + key)
            setattr(arcpy.env, key, argument(value))
        parameters = [argument(value) for value in request['parameters']]
        # Only an explicit selectedLayer reference creates this descriptor. File
        # paths keep their ordinary whole-dataset meaning.
        for item in request.get('selections', []):
            ids = item['objectIds']
            if len(ids) != item['count'] or not ids:
                raise ValueError('Selection changed or empty; refresh the ArcMap selection.')
            layer = 'gis_agent_selected_' + str(item['parameter'])
            arcpy.MakeFeatureLayer_management(item['source'], layer, item.get('definitionExpression') or None)
            field = arcpy.AddFieldDelimiters(item['source'], item['oidField'])
            where = ' OR '.join(field + ' IN (' + ','.join(str(int(value)) for value in ids[start:start+900]) + ')'
                                for start in range(0, len(ids), 900))
            arcpy.SelectLayerByAttribute_management(layer, 'NEW_SELECTION', where)
            if int(arcpy.GetCount_management(layer).getOutput(0)) != item['count']:
                raise ValueError('Selected object IDs no longer match the dataset.')
            parameters[item['parameter']] = layer
        # Reclassify_sa 特判：旧式 gp.Reclassify_sa 不接受 RemapValue 对象（报 Error in executing tool），
        # 新式 arcpy.sa.Reclassify 的第 4 参是 missing_values（DATA|NODATA），输出必须 raster.save()。
        # 沙箱实测两条路径，仅此组合可靠，故单独处理并直接构造与通用分支同构的结果。
        if request["tool"] == "Reclassify_sa" and hasattr(arcpy.sa, "Reclassify") and len(parameters) >= 4:
            write_progress(request, "executing", 35, "正在执行原生工具 Reclassify_sa…")
            in_raster, reclass_field, remap, out_raster = parameters[0], parameters[1], parameters[2], parameters[3]
            missing_values = text(parameters[4]).upper() if len(parameters) > 4 else "DATA"
            if missing_values not in ("DATA", "NODATA"):
                missing_values = "DATA"
            raster_object = arcpy.sa.Reclassify(in_raster, reclass_field, remap, missing_values)
            raster_object.save(out_raster)
            write_progress(request, "inspecting", 85, "正在收集分析输出与元数据…")
            description = arcpy.Describe(out_raster)
            reference = getattr(description, "spatialReference", None)
            dataset = {
                "source": getattr(description, "catalogPath", out_raster),
                "type": description.dataType,
                "spatialReference": {"name": reference.name, "wkid": reference.factoryCode} if reference else None,
            }
            return dict(tool=request["tool"], engine="ArcGIS Desktop ArcPy", checkedOutExtensions=checked_extensions,
                        outputs=[dict(index=0, value=out_raster, dataset=dataset, addedToMap=False)], messages=[])
        tool = getattr(arcpy, request["tool"], None) or getattr(arcpy.gp, request["tool"], None)
        if tool is None:
            raise RuntimeError("ArcPy 未暴露工具 " + safe_text(request["tool"]) + "，请改用 Reclassify_sa / Con_sa 等基础地理处理工具。")
        write_progress(request, "executing", 35, "正在执行原生工具 " + safe_text(request["tool"]) + "…")
        try:
            result = tool(*parameters)
        except arcpy.ExecuteError:
            raise RuntimeError(arcpy.GetMessages())
        write_progress(request, "inspecting", 85, "正在收集分析输出与元数据…")
        outputs = []
        for index in range(result.outputCount):
            value = text(result.getOutput(index))
            dataset = None
            if os.path.isabs(value) and arcpy.Exists(value):
                description = arcpy.Describe(value)
                reference = getattr(description, "spatialReference", None)
                dataset = {
                    "source": getattr(description, "catalogPath", value),
                    "type": description.dataType,
                    "spatialReference": {"name": reference.name, "wkid": reference.factoryCode} if reference else None,
                }
            elif os.path.isabs(value) and os.path.isfile(value):
                dataset = {"source": value, "type": "File", "spatialReference": None}
            outputs.append(dict(index=index, value=value, dataset=dataset, addedToMap=False))
        messages = [dict(text=safe_text(result.getMessage(i)), severity=result.getSeverity(i))
                    for i in range(result.messageCount)]
        def environment_value(value):
            if value is None:
                return None
            return text(value.exportToString()) if hasattr(value, 'exportToString') else safe_text(value)
        write_progress(request, "done", 100, "地理处理执行完成")
        return dict(tool=request["tool"], engine="ArcGIS Desktop ArcPy", checkedOutExtensions=checked_extensions,
                    outputs=outputs, messages=messages,
                    install=arcpy.GetInstallInfo(), licenseProduct=arcpy.ProductInfo(),
                    environments={key: environment_value(getattr(arcpy.env, key)) for key in allowed})
    finally:
        for ext_name in checked_extensions:
            try:
                arcpy.CheckInExtension(ext_name)
            except Exception:
                pass


def check_arcpy_health(arcpy, request):
    source = request['source']
    temporary = 'in_memory/gis_agent_health_geom'
    if not arcpy.Exists(source):
        return dict(exists=False, source=source)
    desc = arcpy.Describe(source)
    problems = 0
    missing_spatial_index = False
    problem_samples = []
    defect_oids = []
    if hasattr(desc, 'shapeType'):
        try:
            if arcpy.Exists(temporary):
                arcpy.Delete_management(temporary)
            arcpy.CheckGeometry_management(source, temporary)
            with arcpy.da.SearchCursor(temporary, ['FEATURE_ID', 'PROBLEM']) as cur:
                for row in cur:
                    fid = int(row[0])
                    prob = safe_text(row[1])
                    if fid == -1 and 'spatial index' in prob.lower():
                        missing_spatial_index = True
                        continue
                    problems += 1
                    if fid >= 0 and len(defect_oids) < 100 and fid not in defect_oids:
                        defect_oids.append(fid)
                    if len(problem_samples) < 10:
                        problem_samples.append(dict(featureId=fid, problem=prob))
        finally:
            if arcpy.Exists(temporary):
                arcpy.Delete_management(temporary)
    return dict(exists=True, source=source, dataType=desc.dataType, geometryProblems=problems,
                missingSpatialIndex=missing_spatial_index, problemSamples=problem_samples, defectOids=defect_oids)


def repair_arcpy_geometry(arcpy, request):
    source = request['source']
    write_progress(request, "executing", 45, "正在修复矢量图层几何拓扑异常…")
    arcpy.RepairGeometry_management(source, "DELETE_NULL")
    after = check_arcpy_health(arcpy, request)
    after['repaired'] = True
    return after


def extract_arcpy_vector(arcpy, request):
    source = request['source']
    fields = list(request.get('fields') or [])
    where = request.get('where') or None
    limit = min(100000, max(1, int(request.get('limit', 50000))))
    desc = describe_dataset(arcpy, source)
    oid_field = getattr(desc, 'OIDFieldName', None)
    sr = getattr(desc, 'spatialReference', None)
    has_shape = hasattr(desc, 'shapeType')
    shape_type = getattr(desc, 'shapeType', None)
    tokens = []
    if oid_field:
        tokens.append(oid_field)
    for f in fields:
        if f not in tokens:
            tokens.append(f)
    if has_shape:
        if request.get('includeCentroid', True):
            tokens.append('SHAPE@XY')
        if shape_type == 'Polygon':
            tokens.append('SHAPE@AREA')
        elif shape_type == 'Polyline':
            tokens.append('SHAPE@LENGTH')
    records = []
    with arcpy.da.SearchCursor(source, tokens, where_clause=where) as cursor:
        for idx, row in enumerate(cursor):
            if idx >= limit:
                break
            item = {}
            for col_i, token in enumerate(tokens):
                val = row[col_i]
                if token == 'SHAPE@XY':
                    item['_cx'] = float(val[0]) if val and val[0] is not None else None
                    item['_cy'] = float(val[1]) if val and val[1] is not None else None
                elif token == 'SHAPE@AREA':
                    item['_area'] = float(val) if val is not None else 0.0
                elif token == 'SHAPE@LENGTH':
                    item['_length'] = float(val) if val is not None else 0.0
                elif token == oid_field:
                    item['_oid'] = int(val)
                else:
                    if isinstance(val, (int, float)):
                        item[token] = val
                    elif val is None:
                        item[token] = None
                    else:
                        item[token] = safe_text(val)
            records.append(item)
    return dict(
        source=source, shapeType=shape_type, oidField=oid_field, count=len(records),
        spatialReference=dict(name=safe_text(sr.name), wkid=sr.factoryCode, type=safe_text(sr.type),
                              unit=safe_text(sr.linearUnitName if sr.type == 'Projected' else sr.angularUnitName)) if sr else None,
        records=records,
    )


def intersect_land_use(arcpy, request):
    source_a = request['sourceA']
    source_b = request['sourceB']
    field_a = request['fieldA']
    field_b = request['fieldB']
    temp = 'in_memory/gis_agent_lu_intersect'
    write_progress(request, "executing", 30, "正在执行两期土地利用空间叠加分析…")
    try:
        if arcpy.Exists(temp):
            arcpy.Delete_management(temp)
        arcpy.Intersect_analysis([source_a, source_b], temp, "ALL")
        desc = arcpy.Describe(temp)
        names = [f.name for f in desc.fields]
        fa = field_a if field_a in names else next((n for n in names if n.lower() == field_a.lower()), None)
        fb = field_b if field_b in names else next((n for n in names if n.lower() == field_b.lower() and n != fa), None)
        if not fb:
            fb = next((n for n in names if n.lower() == (field_b + "_1").lower()), None)
        if not fa or not fb:
            raise ValueError("叠加结果中找不到分类字段：" + safe_text(field_a) + " / " + safe_text(field_b))
        pairs = {}
        with arcpy.da.SearchCursor(temp, [fa, fb, "SHAPE@AREA"]) as cursor:
            for a, b, area in cursor:
                key = (safe_text(a) if a is not None else "未分类", safe_text(b) if b is not None else "未分类")
                bucket = pairs.get(key)
                if bucket is None:
                    pairs[key] = [float(area or 0.0), 1]
                else:
                    bucket[0] += float(area or 0.0)
                    bucket[1] += 1
        sr = getattr(desc, 'spatialReference', None)
        records = [dict(fromClass=k[0], toClass=k[1], value=v[0], count=v[1]) for k, v in pairs.items()]
        return dict(records=records, unit=safe_text(sr.linearUnitName) if sr and sr.type == 'Projected' else 'mapUnits',
                    spatialReference=dict(name=safe_text(sr.name), wkid=sr.factoryCode) if sr else None)
    finally:
        if arcpy.Exists(temp):
            arcpy.Delete_management(temp)


def backup_arcpy_dataset(arcpy, request):
    source = request['source']
    target = request['target']
    arcpy.env.overwriteOutput = True
    arcpy.Copy_management(source, target)
    return dict(backedUp=True, source=source, target=target)


def restore_arcpy_dataset(arcpy, request):
    backup = request['backup']
    target = request['target']
    arcpy.env.overwriteOutput = True
    arcpy.Copy_management(backup, target)
    return dict(restored=True, backup=backup, target=target)


def run_gdal(request):
    if request.get("action") == "export_figure":
        from analytics_export import export_figure
        return export_figure(request)
    if request.get('action') == 'validate':
        from dataset_quality import raster_quality
        return raster_quality(request['source'], request.get('expected'), request.get('reference'), request.get('resampling'))
    if request.get("action") == "statistics":
        return raster_statistics(request)
    if request.get("action") == "analytics":
        write_progress(request, "computing", 25, "正在执行空间统计与可视化指标计算…")
        from gis_analytics import run_analytics
        res = run_analytics(request)
        write_progress(request, "done", 100, "统计计算完成")
        return res
    if request.get("action") == "pdf":
        return read_pdf(request)
    source, output = request["source"], request["output"]
    if not os.path.isabs(source) or not os.path.isabs(output):
        raise ValueError("Absolute input and output paths are required.")
    if os.path.normcase(os.path.abspath(source)) == os.path.normcase(os.path.abspath(output)):
        raise ValueError("Use a different output path.")
    if os.path.splitext(output)[1].lower() not in (".tif", ".tiff"):
        raise ValueError("Use a .tif or .tiff output.")
    if os.path.exists(output) and not request.get("overwrite"):
        raise ValueError("The output already exists.")
    try:
        from osgeo import gdal
    except ImportError:
        return run_rasterio(request, source, output)
    gdal.UseExceptions()

    options = dict(format="GTiff")
    if request.get("targetWkid"):
        options["dstSRS"] = "EPSG:" + str(request["targetWkid"])
        options["resampleAlg"] = request.get("resampling") or "near"
        options["errorThreshold"] = 0.0
        input_raster = gdal.Open(source)
        if input_raster.GetRasterBand(1).GetNoDataValue() is None:
            # A source value of zero may be valid. Carry footprint validity in an alpha band.
            options["dstAlpha"] = True
        input_raster = None
    if request.get("sourceWkid"):
        options["srcSRS"] = "EPSG:" + str(request["sourceWkid"])
    temporary = output + ".gis-agent-" + str(os.getpid()) + ".tif"
    alpha_file = temporary + ".warp"
    raster = None
    warped = None
    try:
        if options.get("dstAlpha"):
            gdal.SetConfigOption("GDAL_TIFF_INTERNAL_MASK", "YES")
            warped = gdal.Warp(alpha_file, source, **options)
            raster = gdal.Translate(temporary, warped, format="GTiff",
                                    bandList=list(range(1, warped.RasterCount)), maskBand=warped.RasterCount)
        elif request.get("targetWkid"):
            raster = gdal.Warp(temporary, source, **options)
        else:
            raster = gdal.Translate(temporary, source, **options)
        if raster is None:
            raise RuntimeError("GDAL did not produce a raster.")
        raster.FlushCache()
        reference = raster.GetSpatialRef()
        wkid = reference.GetAuthorityCode(None) if reference else None
        expected = request.get("targetWkid")
        if expected and str(expected) != str(wkid):
            raise RuntimeError("Output spatial reference did not match the requested EPSG code.")
        dataset = {
            "source": output, "type": "RasterDataset", "width": raster.RasterXSize, "height": raster.RasterYSize,
            "spatialReference": {"name": reference.GetName(), "wkid": int(wkid) if wkid else None} if reference else None,
        }
        raster = None
        if request.get("overwrite"):
            os.replace(temporary, output)
        else:
            os.rename(temporary, output)
    finally:
        raster = None
        warped = None
        for leftover in (temporary, alpha_file):
            if os.path.exists(leftover):
                os.remove(leftover)
    return {
        "tool": request["tool"], "engine": "GDAL " + gdal.VersionInfo("RELEASE_NAME"),
        "messages": [], "outputs": [dict(index=0, value=output, dataset=dataset, addedToMap=False)],
    }


def raster_statistics(request):
    import numpy as np
    import rasterio
    source = request["source"]
    bands = []
    with rasterio.open(source) as dataset:
        for band in dataset.indexes:
            count, invalid, mean, m2, lo, hi = 0, 0, 0.0, 0.0, None, None
            for _, window in dataset.block_windows(band):
                chunk = dataset.read(band, window=window, masked=True)
                values = chunk.compressed().astype("float64")
                values = values[np.isfinite(values)]
                invalid += chunk.size - len(values)
                if len(values) == 0:
                    continue
                n = len(values)
                block_mean = float(values.mean())
                delta = block_mean - mean
                m2 += float(np.square(values - block_mean).sum()) + delta * delta * count * n / (count + n)
                mean += delta * n / (count + n)
                count += n
                lo = float(values.min()) if lo is None else min(lo, float(values.min()))
                hi = float(values.max()) if hi is None else max(hi, float(values.max()))
            bands.append(dict(band=band, validPixels=count, invalidPixels=invalid, minimum=lo, maximum=hi,
                              mean=mean if count else None, standardDeviation=(max(0.0, m2 / count) ** 0.5) if count else None))
        return dict(source=source, engine="Rasterio " + rasterio.__version__, exact=True, bands=bands,
                    width=dataset.width, height=dataset.height,
                    spatialReference=dict(wkid=dataset.crs.to_epsg(), name=dataset.crs.to_string()) if dataset.crs else None)


def read_pdf(request):
    from pypdf import PdfReader
    source = request["source"]
    if os.path.getsize(source) > 64 * 1024 * 1024:
        raise ValueError("PDF exceeds 64MB. Export the required pages first.")
    reader = PdfReader(source)
    if reader.is_encrypted:
        if reader.decrypt("") == 0:
            raise ValueError("This PDF requires a password. Export a readable copy first.")
    start = max(1, int(request.get("startPage", 1)))
    end = min(len(reader.pages), start + min(5, max(1, int(request.get("limit", 2)))) - 1)
    pages = []
    budget = min(24000, max(512, int(request.get("maxCharacters", 4000))))
    next_page = start
    next_character = max(0, int(request.get("startCharacter", 0)))
    for index in range(start - 1, end):
        content = reader.pages[index].extract_text() or ""
        offset = min(next_character, len(content)) if index == start - 1 else 0
        remaining = content[offset:]
        clipped = len(remaining) > budget
        pages.append(dict(page=index + 1, startCharacter=offset, text=remaining[:budget], textClipped=clipped))
        taken = min(budget, len(remaining))
        budget -= taken
        next_page = index + 1 if clipped else index + 2
        next_character = offset + taken if clipped else 0
        if budget <= 0:
            break
    last = pages[-1]["page"] if pages else start - 1
    return dict(source=source, format="pdf", pageCount=len(reader.pages), pages=pages,
                hasMore=next_page <= len(reader.pages), nextPage=next_page, nextCharacter=next_character,
                requiresOCR=bool(pages) and not any(page["text"].strip() for page in pages),
                note="Text extraction only; image-only scanned pages require OCR. Page numbers are one-based.")


def run_rasterio(request, source, output):
    import numpy
    import rasterio
    from rasterio.crs import CRS
    from rasterio.enums import ColorInterp, Resampling
    from rasterio.shutil import copy
    from rasterio.vrt import WarpedVRT

    temporary = output + ".gis-agent-" + str(os.getpid()) + ".tif"
    expected = request.get("targetWkid")
    try:
        with rasterio.Env(GDAL_TIFF_INTERNAL_MASK=True):
            with rasterio.open(source) as src:
                if not expected:
                    copy(src, temporary, driver="GTiff")
                else:
                    resampling = request.get("resampling", "near")
                    method = Resampling.nearest if resampling == "near" else Resampling[resampling]
                    src_crs = CRS.from_epsg(request["sourceWkid"]) if request.get("sourceWkid") else src.crs
                    if src_crs is None:
                        raise ValueError("The source raster has no spatial reference. Supply its EPSG code.")
                    add_alpha = src.nodata is None and ColorInterp.alpha not in src.colorinterp
                    with WarpedVRT(src, src_crs=src_crs, crs=CRS.from_epsg(expected),
                                   resampling=method, add_alpha=add_alpha, tolerance=0.0) as vrt:
                        profile = src.profile.copy()
                        profile.update(driver="GTiff", width=vrt.width, height=vrt.height,
                                       crs=vrt.crs, transform=vrt.transform)
                        with rasterio.open(temporary, "w", **profile) as target:
                            target.colorinterp = src.colorinterp
                            for _, window in target.block_windows(1):
                                target.write(vrt.read(src.indexes, window=window), window=window)
                                if add_alpha:
                                    alpha = vrt.read(vrt.count, window=window)
                                    target.write_mask(numpy.where(alpha > 0, 255, 0).astype("uint8"), window=window)
                                elif src.nodata is None:
                                    target.write_mask(vrt.dataset_mask(window=window), window=window)
            with rasterio.open(temporary) as result:
                wkid = result.crs.to_epsg() if result.crs else None
                if expected and wkid != expected:
                    raise RuntimeError("Output spatial reference did not match the requested EPSG code.")
                dataset = {
                    "source": output, "type": "RasterDataset", "width": result.width, "height": result.height,
                    "spatialReference": {"name": result.crs.to_string(), "wkid": wkid} if result.crs else None,
                }
        if request.get("overwrite"):
            os.replace(temporary, output)
        else:
            os.rename(temporary, output)
    finally:
        if os.path.exists(temporary):
            os.remove(temporary)
    return {
        "tool": request["tool"], "engine": "Rasterio " + rasterio.__version__ + " / GDAL " + rasterio.__gdal_version__,
        "messages": [], "outputs": [dict(index=0, value=output, dataset=dataset, addedToMap=False)],
    }


if __name__ == "__main__":
    request_path, result_path = sys.argv[1:3]
    try:
        with io.open(request_path, "r", encoding="utf-8") as source_json:
            request = json.load(source_json)
        result = run_gdal(request) if request.get("engine") == "gdal" else run_arcpy(request)
    except Exception as error:
        result = {"error": safe_text(error)}
        traceback.print_exc(file=sys.stderr)
    with io.open(result_path, "w", encoding="utf-8") as result_json:
        result_json.write(text(json.dumps(result, ensure_ascii=True)))
