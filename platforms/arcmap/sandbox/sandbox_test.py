# -*- coding: utf-8 -*-
"""GIS 分析沙箱：生成合成数据 -> 走 Agent 真实工具链（gp_worker.py / dataset_quality.py）执行 -> 断言 -> 输出报告。

用法（必须用 ArcGIS 10.8 自带 Python 2.7 运行）：
    python sandbox_test.py [沙箱输出目录]

环境变量：
    GIS_SANDBOX_WORKER  指定 gp_worker.py 副本（如 ArcMap 安装目录），验证已部署版本。
    GIS_SANDBOX_GDAL_PYTHON  指定具备 rasterio/osgeo 的解释器，用于 GDAL 引擎用例。
    GIS_SANDBOX_ONLY    raster / vector / engine，只运行其中一组。

覆盖用例：
    栅格：值重分类、区间重分类、重投影、坡度、掩膜提取、分区统计表、栅格转面、
          重采样、栅格裁剪、按属性提取、栅格相加、坡向、焦点统计、栅格转点、分区几何统计
    矢量：投影、缓冲、裁剪、相交（面积守恒）、空间连接、融合、属性筛选、几何健康、
          要素转点、近邻分析、合并、联合、擦除、字段计算、面转线
    校验：正向断言 + 反例（值域/允许值/要素数断言必须能失败）
    引擎：GDAL 重投影与统计（环境具备 rasterio/osgeo 时才执行）
"""
from __future__ import print_function

import json
import os
import shutil
import subprocess
import sys
import tempfile

if sys.version_info[0] == 2:
    try:
        reload(sys)
        sys.setdefaultencoding("utf-8")
    except Exception:
        pass

# 可用 GIS_SANDBOX_WORKER 指定 gp_worker.py 副本（如 ArcMap 安装目录），验证已部署版本。
WORKER = os.environ.get("GIS_SANDBOX_WORKER") or os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "gp_worker.py")
PY = sys.executable
# ArcGIS 自带的 Python 2.7 没有 rasterio/osgeo；可用 GIS_SANDBOX_GDAL_PYTHON 指向产品自带的栅格运行环境。
GDAL_PY = os.environ.get("GIS_SANDBOX_GDAL_PYTHON") or PY


def python_has(python, name):
    """在指定解释器里探测模块，避免把“沙箱解释器缺依赖”误判为功能失败。"""
    try:
        process = subprocess.Popen([python, "-c", "import " + name],
                                   stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        process.communicate()
        return process.returncode == 0
    except Exception:
        return False


try:
    text_type = unicode
except NameError:
    text_type = str


def safe_text(value):
    """ArcPy 中文异常可能是 GBK 字节串，统一转成 unicode，避免写报告时编码崩溃。"""
    if isinstance(value, text_type):
        return value
    if isinstance(value, str):
        for encoding in ("utf-8", "mbcs", "gbk"):
            try:
                return value.decode(encoding)
            except UnicodeDecodeError:
                pass
        return value.decode("utf-8", "replace")
    return value


def sanitize(value):
    """递归清洗报告内容，保证 json.dumps 只处理 unicode。"""
    if isinstance(value, str):
        return safe_text(value)
    if isinstance(value, list):
        return [sanitize(item) for item in value]
    if isinstance(value, dict):
        return dict((sanitize(key), sanitize(item)) for key, item in value.items())
    return value


HAVE_OSGEO = python_has(GDAL_PY, "osgeo")
HAVE_RASTERIO = python_has(GDAL_PY, "rasterio")


def run_worker(request, workspace, python=PY):
    """与 AgentPanel -> GeoprocessWorker 完全相同的调用方式：request/result 落盘，子进程执行 gp_worker.py。"""
    request_path = os.path.join(workspace, "request.json")
    result_path = os.path.join(workspace, "result.json")
    with open(request_path, "w") as handle:
        handle.write(json.dumps(request))
    if os.path.exists(result_path):
        os.remove(result_path)
    process = subprocess.Popen([python, WORKER, request_path, result_path],
                               stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    _, stderr = process.communicate()
    if not os.path.exists(result_path):
        raise RuntimeError("gp_worker 未产出结果：" + stderr.decode("utf-8", "replace")[:800])
    with open(result_path, "r") as handle:
        return json.load(handle)


def tool_call(workspace, request, python=PY):
    """执行一次 gp_worker 请求，返回 (结果, 错误文本)。错误统一转成文本，避免中断整轮测试。"""
    try:
        result = run_worker(request, workspace, python)
    except Exception as error:
        return None, str(error)
    if isinstance(result, dict) and result.get("error"):
        return result, result["error"]
    return result, None


def record(report, label, status, **extra):
    case = {"case": label, "status": status}
    case.update(sanitize(extra))
    report["cases"].append(case)
    return case


def first_output(result):
    outputs = (result or {}).get("outputs") or []
    return outputs[0]["value"] if outputs else None


def run_tool(report, workspace, label, request, python=PY):
    """执行工具并记录执行结果；失败时直接记 FAIL 并返回 None。"""
    result, error = tool_call(workspace, request, python)
    if error:
        record(report, label, "failed", error=error)
        return None
    record(report, label, "passed", output=first_output(result))
    return result


def extract_records(report, workspace, label, source, fields=None, limit=1000):
    """通过真实 extract_vector 读取要素，供面积/属性断言使用；读取失败记为 FAIL。"""
    request = {"engine": "arcpy", "action": "extract_vector", "source": source, "limit": limit}
    if fields:
        request["fields"] = fields
    result, error = tool_call(workspace, request)
    if error:
        record(report, label, "failed", error=error)
        return None
    return result


def total_area(records):
    """累计要素面积，面积缺失按 0 处理，避免单条异常中断整轮断言。"""
    return sum(float(item.get("_area") or 0.0) for item in (records or []))


def area_close(actual, expected, tolerance=0.01):
    """相对误差判断；expected 为 0 时退化为绝对判断。"""
    if not expected:
        return abs(actual) < 1e-9
    return abs(actual - expected) / expected < tolerance


def validate(report, workspace, label, source, expected, geometry=False, expect="passed"):
    """调用真实校验链（arcpy_quality），正向要求全通过，反向要求确实失败。"""
    result, error = tool_call(workspace, {"engine": "arcpy", "action": "validate", "source": source,
                                          "expected": expected, "geometry": bool(geometry)})
    if error:
        record(report, label, "failed", error="校验请求失败：" + error)
        return None
    checks = result.get("checks") or []
    failed = [item for item in checks if item.get("status") == "failed"]
    review = [item for item in checks if item.get("status") in ("review_required", "unsupported")]
    if expect == "failed":
        # 反例：必须真的产生 failed，否则说明断言形同虚设。
        ok = result.get("status") == "failed" and bool(failed)
    else:
        ok = result.get("status") == "passed" and not failed and not review
    record(report, label, "passed" if ok else "failed", source=source, expected=expected,
           observedStatus=result.get("status"), failedChecks=failed[:6], reviewChecks=review[:6],
           error=None if ok else "校验结果不符合预期（要求 %s）" % expect)
    return result


def assert_true(report, label, condition, **extra):
    record(report, label, "passed" if condition else "failed", error=None if condition else "断言未通过", **extra)


def record_skip(report, label, reason):
    record(report, label, "skipped", reason=reason)


def make_fixtures(folder):
    """生成合成数据：土地覆盖栅格、带属性点、UTM 掩膜区、两期地块、连续 DEM。"""
    import arcpy
    import numpy

    # 1. 土地覆盖栅格：8x8，值 1..8 各 8 个像元，落在上海附近（121.40E, 31.20N）。
    grid = numpy.array([value for value in range(1, 9) for _ in range(8)], dtype="int32").reshape(8, 8)
    raster = arcpy.NumPyArrayToRaster(grid, arcpy.Point(121.40, 31.20), 0.01, 0.01, value_to_nodata=0)
    landcover = os.path.join(folder, "landcover_fixture.tif")
    arcpy.CopyRaster_management(raster, landcover)
    arcpy.DefineProjection_management(landcover, arcpy.SpatialReference(4326))

    # 2. 4 个点，带 CODE 0..3，间距约 0.02 度（约 1.9km），供投影/缓冲/裁剪/筛选使用。
    points = os.path.join(folder, "points_wgs84.shp")
    arcpy.CreateFeatureclass_management(folder, "points_wgs84.shp", "POINT",
                                        spatial_reference=arcpy.SpatialReference(4326))
    arcpy.AddField_management(points, "CODE", "SHORT")
    with arcpy.da.InsertCursor(points, ["SHAPE@XY", "CODE"]) as cursor:
        for index in range(4):
            cursor.insertRow([(121.40 + index * 0.02, 31.20), index])

    # 3. 投影到 UTM 51N，用真实坐标推导后续几何，避免手算坐标写错。
    points_utm = os.path.join(folder, "points_utm51n.shp")
    arcpy.Project_management(points, points_utm, arcpy.SpatialReference(32651))
    with arcpy.da.SearchCursor(points_utm, ["SHAPE@XY", "CODE"]) as cursor:
        coordinates = sorted(((float(row[0][0]), float(row[0][1]), int(row[1])) for row in cursor),
                             key=lambda item: item[2])
    x0, y0 = coordinates[0][0], coordinates[0][1]
    x2, x3 = coordinates[2][0], coordinates[3][0]

    def rectangle(name, xmin, ymin, xmax, ymax, label):
        path = os.path.join(folder, name)
        arcpy.CreateFeatureclass_management(folder, name, "POLYGON",
                                            spatial_reference=arcpy.SpatialReference(32651))
        arcpy.AddField_management(path, "CLASS", "TEXT", field_length=10)
        geometry = arcpy.Polygon(arcpy.Array([arcpy.Point(xmin, ymin), arcpy.Point(xmax, ymin),
                                              arcpy.Point(xmax, ymax), arcpy.Point(xmin, ymax)]),
                                 arcpy.SpatialReference(32651))
        with arcpy.da.InsertCursor(path, ["SHAPE@", "CLASS"]) as cursor:
            cursor.insertRow([geometry, label])
        return path

    # 4. 掩膜/裁剪区：覆盖第 3、4 个点，裁剪断言 count=2；同时用于栅格掩膜提取。
    zone = rectangle("zone_utm51n.shp", x2 - 500, y0 - 2000, x3 + 500, y0 + 2000, "Z")
    arcpy.AddField_management(zone, "ZONE", "LONG")
    arcpy.CalculateField_management(zone, "ZONE", "1", "PYTHON_9.3")

    # 5. 两期地块：B 完全落在 A 内，交集面积可由点间距精确推算（(x3-x2) * 1000 平方米）。
    parcels_a = rectangle("parcels_a.shp", x0 - 500, y0 - 1000, x3 + 500, y0 + 1000, "A")
    parcels_b = rectangle("parcels_b.shp", x2, y0 - 500, x3, y0 + 500, "B")
    expected_intersection_area = abs(x3 - x2) * 1000.0

    # 6. 连续 DEM：X 方向每像元升高 10 米（坡度约 5.7 度），用于坡度分析。
    dem_grid = numpy.array([[column * 10.0 for column in range(16)] for _ in range(16)], dtype="float32")
    dem_raster = arcpy.NumPyArrayToRaster(dem_grid, arcpy.Point(350000.0, 3450000.0), 100.0, 100.0)
    dem = os.path.join(folder, "dem_utm51n.tif")
    arcpy.CopyRaster_management(dem_raster, dem)
    arcpy.DefineProjection_management(dem, arcpy.SpatialReference(32651))

    return dict(landcover=landcover, points=points, points_utm=points_utm, zone=zone,
                parcels_a=parcels_a, parcels_b=parcels_b, dem=dem,
                expected_intersection_area=expected_intersection_area,
                expected_area_a=(x3 - x0 + 1000.0) * 2000.0, expected_area_b=expected_intersection_area)


def raster_cases(report, workspace, fixtures):
    """栅格分析用例。"""
    landcover = fixtures["landcover"]

    # R1 值重分类 7、8 -> 6（用户真实失败场景的端到端回归）。
    output = os.path.join(workspace, "reclass_7_8_to_6.tif")
    if run_tool(report, workspace, "R1 值重分类 7、8 为 6（执行）",
                {"engine": "arcpy", "tool": "Reclassify_sa", "overwrite": True,
                 "parameters": [landcover, "Value", {"__gpType": "remap_value", "rows": [[7, 6], [8, 6]]}, output]}):
        validate(report, workspace, "R1 值域断言（7、8 必须消失，6 必须出现）", output,
                 {"forbiddenValues": [7, 8], "presentValues": [6]})

    # R2 区间重分类：1-4 -> 10，5-8 -> 20，覆盖 RemapRange 分支。
    output = os.path.join(workspace, "reclass_range.tif")
    if run_tool(report, workspace, "R2 区间重分类 1-4 为 10、5-8 为 20（执行）",
                {"engine": "arcpy", "tool": "Reclassify_sa", "overwrite": True,
                 "parameters": [landcover, "Value",
                                {"__gpType": "remap_value", "rows": [[1, 4, 10], [5, 8, 20]]}, output]}):
        validate(report, workspace, "R2 值域断言（旧值 1-8 全部消失，10、20 出现）", output,
                 {"forbiddenValues": [1, 2, 3, 4, 5, 6, 7, 8], "presentValues": [10, 20]})

    # R3 栅格重投影 WGS84 -> UTM 51N。
    projected = os.path.join(workspace, "landcover_utm51n.tif")
    if run_tool(report, workspace, "R3 栅格重投影到 UTM 51N（执行）",
                {"engine": "arcpy", "tool": "ProjectRaster_management", "overwrite": True,
                 "parameters": [landcover, projected, {"wkid": 32651}, "NEAREST", "#", "#", "#"]}):
        validate(report, workspace, "R3 坐标系断言（EPSG:32651）", projected, {"wkid": 32651})

    # R4 坡度分析：连续 DEM 的坡度应非负且存在非零坡度。
    slope = os.path.join(workspace, "dem_slope.tif")
    if run_tool(report, workspace, "R4 坡度分析（执行）",
                {"engine": "arcpy", "tool": "Slope_sa", "overwrite": True,
                 "parameters": [fixtures["dem"], slope, "DEGREE"]}):
        result = validate(report, workspace, "R4 坡度值域断言（非负、EPSG:32651）", slope,
                          {"wkid": 32651, "minimum": 0})
        if result:
            band = ((result.get("details") or {}).get("bands") or [{}])[0]
            assert_true(report, "R4 坡度存在正坡度值", band.get("maximum") is not None and band.get("maximum") > 0,
                        observedMaximum=band.get("maximum"))

    # R5 掩膜提取：掩膜区只覆盖栅格一部分，有效像元必须减少。
    masked = os.path.join(workspace, "landcover_masked.tif")
    if run_tool(report, workspace, "R5 按掩膜提取（执行）",
                {"engine": "arcpy", "tool": "ExtractByMask_sa", "overwrite": True,
                 "parameters": [projected, fixtures["zone"], masked]}):
        result = validate(report, workspace, "R5 掩膜后有效像元存在且少于原图 64 个", masked,
                          {"minValidPixels": 1, "maxValidPixels": 63})
        if result:
            valid = (result.get("details") or {}).get("validPixels")
            assert_true(report, "R5 掩膜有效像元计数落在 (0, 64)", valid is not None and 0 < valid < 64,
                        observedValidPixels=valid)

    # R6 分区统计表：单个分区应产出 1 行记录。
    table = os.path.join(workspace, "zonal_stats.dbf")
    if run_tool(report, workspace, "R6 分区统计表（执行）",
                {"engine": "arcpy", "tool": "ZonalStatisticsAsTable_sa", "overwrite": True,
                 "parameters": [fixtures["zone"], "ZONE", projected, table, "DATA", "ALL"]}):
        validate(report, workspace, "R6 分区统计表行数断言（1 行）", table, {"count": 1})

    # R7 栅格转面：8 个类别各占整行，应生成 8 个面。
    polygons = os.path.join(workspace, "landcover_polygons.shp")
    if run_tool(report, workspace, "R7 栅格转面（执行）",
                {"engine": "arcpy", "tool": "RasterToPolygon_conversion", "overwrite": True,
                 "parameters": [landcover, polygons, "NO_SIMPLIFY", "Value"]}):
        validate(report, workspace, "R7 栅格转面要素数断言（8 个类别）", polygons, {"count": 8})

    # R8 反例：原图仍含 7、8，值域断言必须真的失败（防止校验形同虚设）。
    validate(report, workspace, "R8 反例：原图含 7、8，值域断言必须失败", landcover,
             {"forbiddenValues": [7, 8]}, expect="failed")

    # R9 重采样：DEM 100m 像元 -> 200m，宽高应减半为 8x8。
    resampled = os.path.join(workspace, "dem_resampled_200m.tif")
    if run_tool(report, workspace, "R9 重采样 100m -> 200m（执行）",
                {"engine": "arcpy", "tool": "Resample_management", "overwrite": True,
                 "parameters": [fixtures["dem"], resampled, 200, "NEAREST"]}):
        validate(report, workspace, "R9 重采样尺寸与值域断言（8x8、0-150 米）", resampled,
                 {"wkid": 32651, "width": 8, "height": 8, "minimum": 0, "maximum": 150, "minValidPixels": 64})

    # R10 栅格裁剪：按 WGS84 矩形裁掉一半，结果应恰好 4x4 且只含南侧类别值。
    clipped_raster = os.path.join(workspace, "landcover_clip.tif")
    if run_tool(report, workspace, "R10 栅格裁剪到一半范围（执行）",
                {"engine": "arcpy", "tool": "Clip_management", "overwrite": True,
                 "parameters": [landcover, "121.40 31.20 121.44 31.24", clipped_raster, "#", "#", "NONE"]}):
        validate(report, workspace, "R10 裁剪尺寸与值域断言（4x4、值 5-8）", clipped_raster,
                 {"width": 4, "height": 4, "minimum": 5, "maximum": 8,
                  "presentValues": [5, 8], "minValidPixels": 16, "maxValidPixels": 16})

    # R11 反例：裁剪结果只含 5-8，断言 allowedValues=6-8 必须失败（证明允许值断言真实执行）。
    validate(report, workspace, "R11 反例：裁剪结果含 5，allowedValues 断言必须失败", clipped_raster,
             {"allowedValues": [6, 7, 8]}, expect="failed")

    # R12 按属性提取：VALUE >= 6 应只保留 6、7、8 三类共 24 个像元。
    extracted = os.path.join(workspace, "landcover_high.tif")
    if run_tool(report, workspace, "R12 按属性提取 VALUE >= 6（执行）",
                {"engine": "arcpy", "tool": "ExtractByAttributes_sa", "overwrite": True,
                 "parameters": [landcover, "VALUE >= 6", extracted]}):
        validate(report, workspace, "R12 提取值域与像元守恒断言（仅 6-8、24 个像元）", extracted,
                 {"allowedValues": [6, 7, 8], "minValidPixels": 24, "maxValidPixels": 24})

    # R13 栅格计算：自身相加，值域应翻倍为 2-16。
    summed = os.path.join(workspace, "landcover_plus.tif")
    if run_tool(report, workspace, "R13 栅格相加（执行）",
                {"engine": "arcpy", "tool": "Plus_sa", "overwrite": True,
                 "parameters": [landcover, landcover, summed]}):
        validate(report, workspace, "R13 栅格相加值域断言（2-16）", summed,
                 {"minimum": 2, "maximum": 16, "presentValues": [2, 16], "minValidPixels": 64})

    # R14 坡向：东西向均匀坡面的坡向恒为 270 度（正西）。
    aspect = os.path.join(workspace, "dem_aspect.tif")
    if run_tool(report, workspace, "R14 坡向分析（执行）",
                {"engine": "arcpy", "tool": "Aspect_sa", "overwrite": True,
                 "parameters": [fixtures["dem"], aspect, "PLANAR"]}):
        validate(report, workspace, "R14 坡向值域断言（全部 270 度）", aspect,
                 {"wkid": 32651, "allowedValues": [270], "minValidPixels": 196, "maxValidPixels": 196})

    # R15 焦点统计：3x3 均值平滑后值域仍应落在 1-8。
    focal = os.path.join(workspace, "landcover_focal.tif")
    if run_tool(report, workspace, "R15 焦点统计 3x3 均值（执行）",
                {"engine": "arcpy", "tool": "FocalStatistics_sa", "overwrite": True,
                 "parameters": [landcover, focal, "RECTANGLE 3 3 CELL", "MEAN"]}):
        validate(report, workspace, "R15 焦点统计值域断言（1-8、64 个像元）", focal,
                 {"minimum": 1, "maximum": 8, "minValidPixels": 64})

    # R16 栅格转点：8x8 栅格应生成 64 个点。
    raster_points = os.path.join(workspace, "landcover_points.shp")
    if run_tool(report, workspace, "R16 栅格转点（执行）",
                {"engine": "arcpy", "tool": "RasterToPoint_conversion", "overwrite": True,
                 "parameters": [landcover, raster_points, "Value"]}):
        validate(report, workspace, "R16 栅格转点要素数断言（64 个点）", raster_points, {"count": 64})

    # R17 分区几何统计：单个分区应产出 1 行面积/周长记录。
    geometry_table = os.path.join(workspace, "zonal_geometry.dbf")
    if run_tool(report, workspace, "R17 分区几何统计表（执行）",
                {"engine": "arcpy", "tool": "ZonalGeometryAsTable_sa", "overwrite": True,
                 "parameters": [fixtures["zone"], "ZONE", geometry_table, "#"]}):
        validate(report, workspace, "R17 分区几何统计行数断言（1 行）", geometry_table, {"count": 1})


def vector_cases(report, workspace, fixtures):
    """矢量分析用例。"""
    points_utm = os.path.join(workspace, "points_project.shp")
    if not run_tool(report, workspace, "V1 矢量投影到 UTM 51N（执行）",
                    {"engine": "arcpy", "tool": "Project_management", "overwrite": True,
                     "parameters": [fixtures["points"], points_utm, {"wkid": 32651}]}):
        return
    validate(report, workspace, "V1 坐标系与要素数断言", points_utm, {"wkid": 32651, "count": 4})

    buffered = os.path.join(workspace, "points_buffer.shp")
    if not run_tool(report, workspace, "V2 10km 缓冲（执行）",
                    {"engine": "arcpy", "tool": "Buffer_analysis", "overwrite": True,
                     "parameters": [points_utm, buffered, "10000 Meters"]}):
        return
    validate(report, workspace, "V2 缓冲要素数断言（4 个点 -> 4 个面）", buffered, {"count": 4})

    clipped = os.path.join(workspace, "points_clipped.shp")
    if run_tool(report, workspace, "V3 面裁剪点（执行）",
                {"engine": "arcpy", "tool": "Clip_analysis", "overwrite": True,
                 "parameters": [points_utm, fixtures["zone"], clipped]}):
        validate(report, workspace, "V3 裁剪要素数断言（面内恰好 2 个点）", clipped, {"count": 2})
        health, error = tool_call(workspace, {"engine": "arcpy", "action": "health_geometry", "source": clipped})
        if error:
            record(report, "V9 几何健康检查", "failed", error=error)
        else:
            assert_true(report, "V9 几何健康检查（0 个问题）", health.get("geometryProblems") == 0,
                        observed=health.get("geometryProblems"))

    overlapped = os.path.join(workspace, "parcels_intersect.shp")
    if run_tool(report, workspace, "V4 两期地块相交（执行）",
                {"engine": "arcpy", "tool": "Intersect_analysis", "overwrite": True,
                 "parameters": [[fixtures["parcels_a"], fixtures["parcels_b"]], overlapped, "ALL"]}):
        result, error = tool_call(workspace, {"engine": "arcpy", "action": "extract_vector",
                                              "source": overlapped, "fields": ["CLASS"], "limit": 10})
        if error:
            record(report, "V4 相交面积断言", "failed", error=error)
        else:
            records = result.get("records") or []
            total = total_area(records)
            wanted = fixtures["expected_intersection_area"]
            deviation = abs(total - wanted) / wanted if wanted else 1.0
            assert_true(report, "V4 相交面积断言（1 个面，面积误差小于 1%）",
                        len(records) == 1 and deviation < 0.01,
                        observedArea=total, expectedArea=wanted, features=len(records))

    joined = os.path.join(workspace, "points_join.shp")
    if run_tool(report, workspace, "V5 点与地块空间连接（执行）",
                {"engine": "arcpy", "tool": "SpatialJoin_analysis", "overwrite": True,
                 "parameters": [points_utm, fixtures["parcels_a"], joined,
                                "JOIN_ONE_TO_ONE", "KEEP_ALL", "#", "INTERSECT"]}):
        validate(report, workspace, "V5 空间连接要素数断言（保留全部 4 个点）", joined, {"count": 4})

    # V6 融合：缓冲结果加常量字段后融合，应合并为 1 个要素。
    try:
        import arcpy
        arcpy.AddField_management(buffered, "GROUP", "SHORT")
        arcpy.CalculateField_management(buffered, "GROUP", "1", "PYTHON_9.3")
        dissolved = os.path.join(workspace, "points_buffer_dissolve.shp")
        if run_tool(report, workspace, "V6 按字段融合（执行）",
                    {"engine": "arcpy", "tool": "Dissolve_management", "overwrite": True,
                     "parameters": [buffered, dissolved, "GROUP"]}):
            validate(report, workspace, "V6 融合要素数断言（合并为 1 个）", dissolved, {"count": 1})
    except Exception as error:
        record(report, "V6 按字段融合（执行）", "failed", error=str(error))

    # V7 属性筛选：CODE = 2 应只保留 1 个点。
    selected = os.path.join(workspace, "points_selected.shp")
    if run_tool(report, workspace, "V7 属性筛选 CODE=2（执行）",
                {"engine": "arcpy", "tool": "Select_analysis", "overwrite": True,
                 "parameters": [points_utm, selected, "CODE = 2"]}):
        validate(report, workspace, "V7 筛选要素数断言（1 个点）", selected, {"count": 1})

    # V8 反例：缓冲只有 4 个要素，minCount=5 必须失败。
    validate(report, workspace, "V8 反例：缓冲要素数不足 5，断言必须失败", buffered,
             {"minCount": 5}, expect="failed")

    # V10 要素转点：1 个地块应生成 1 个内部点。
    center = os.path.join(workspace, "parcels_center.shp")
    if run_tool(report, workspace, "V10 要素转点（执行）",
                {"engine": "arcpy", "tool": "FeatureToPoint_management", "overwrite": True,
                 "parameters": [fixtures["parcels_a"], center, "INSIDE"]}):
        validate(report, workspace, "V10 要素转点要素数断言（1 个点）", center, {"count": 1})

    # V11 近邻分析：4 个点全部位于 parcels_a 内，最近距离必须为 0。
    near_copy = os.path.join(workspace, "points_near.shp")
    if run_tool(report, workspace, "V11 复制点要素用于近邻分析（执行）",
                {"engine": "arcpy", "tool": "CopyFeatures_management", "overwrite": True,
                 "parameters": [points_utm, near_copy]}):
        if run_tool(report, workspace, "V11 近邻分析（执行）",
                    {"engine": "arcpy", "tool": "Near_analysis", "overwrite": True,
                     "parameters": [near_copy, fixtures["parcels_a"], "#", "LOCATION"]}):
            result = extract_records(report, workspace, "V11 近邻结果读取", near_copy,
                                     ["CODE", "NEAR_DIST", "NEAR_FID"])
            if result:
                rows = result.get("records") or []
                distances = [float(row.get("NEAR_DIST") or 0.0) for row in rows]
                assert_true(report, "V11 近邻距离断言（4 个点均在面内、距离为 0）",
                            len(rows) == 4 and all(distance == 0 for distance in distances),
                            observedDistances=distances)

    # V12 合并：两期地块合并后 2 个要素，面积等于两期之和。
    merged = os.path.join(workspace, "parcels_merge.shp")
    if run_tool(report, workspace, "V12 合并两期地块（执行）",
                {"engine": "arcpy", "tool": "Merge_management", "overwrite": True,
                 "parameters": [[fixtures["parcels_a"], fixtures["parcels_b"]], merged]}):
        validate(report, workspace, "V12 合并要素数断言（2 个）", merged, {"count": 2})
        result = extract_records(report, workspace, "V12 合并结果面积读取", merged)
        if result:
            area = total_area(result.get("records"))
            wanted = fixtures["expected_area_a"] + fixtures["expected_area_b"]
            assert_true(report, "V12 合并面积守恒断言（两期面积之和）", area_close(area, wanted),
                        observedArea=area, expectedArea=wanted)

    # V13 联合：B 完全在 A 内，并集面积应等于 A 的面积。
    unioned = os.path.join(workspace, "parcels_union.shp")
    if run_tool(report, workspace, "V13 两期地块联合（执行）",
                {"engine": "arcpy", "tool": "Union_analysis", "overwrite": True,
                 "parameters": [[fixtures["parcels_a"], fixtures["parcels_b"]], unioned, "ALL"]}):
        result = extract_records(report, workspace, "V13 联合结果面积读取", unioned)
        if result:
            area = total_area(result.get("records"))
            wanted = fixtures["expected_area_a"]
            assert_true(report, "V13 联合面积断言（并集面积等于 A）", area_close(area, wanted),
                        observedArea=area, expectedArea=wanted, features=len(result.get("records") or []))

    # V14 擦除：A 抹去 B 后应剩 1 个面，面积为两期面积之差。
    erased = os.path.join(workspace, "parcels_erase.shp")
    if run_tool(report, workspace, "V14 地块擦除（执行）",
                {"engine": "arcpy", "tool": "Erase_analysis", "overwrite": True,
                 "parameters": [fixtures["parcels_a"], fixtures["parcels_b"], erased]}):
        validate(report, workspace, "V14 擦除要素数断言（1 个）", erased, {"count": 1})
        result = extract_records(report, workspace, "V14 擦除结果面积读取", erased)
        if result:
            area = total_area(result.get("records"))
            wanted = fixtures["expected_area_a"] - fixtures["expected_area_b"]
            assert_true(report, "V14 擦除面积守恒断言（A 减 B）", area_close(area, wanted),
                        observedArea=area, expectedArea=wanted)

    # V15 字段计算：CODE 全部加 10，应变为 10-13。
    calculated = os.path.join(workspace, "points_calc.shp")
    if run_tool(report, workspace, "V15 复制点要素用于字段计算（执行）",
                {"engine": "arcpy", "tool": "CopyFeatures_management", "overwrite": True,
                 "parameters": [points_utm, calculated]}):
        if run_tool(report, workspace, "V15 字段计算 CODE + 10（执行）",
                    {"engine": "arcpy", "tool": "CalculateField_management", "overwrite": True,
                     "parameters": [calculated, "CODE", "!CODE! + 10", "PYTHON_9.3"]}):
            result = extract_records(report, workspace, "V15 字段计算结果读取", calculated, ["CODE"])
            if result:
                values = sorted(row.get("CODE") for row in (result.get("records") or []))
                assert_true(report, "V15 字段计算值断言（10、11、12、13）", values == [10, 11, 12, 13],
                            observedValues=values)

    # V16 面转线：单个地块应生成 1 条闭合线要素。
    lines = os.path.join(workspace, "parcels_lines.shp")
    if run_tool(report, workspace, "V16 面转线（执行）",
                {"engine": "arcpy", "tool": "PolygonToLine_management", "overwrite": True,
                 "parameters": [fixtures["parcels_a"], lines]}):
        validate(report, workspace, "V16 面转线要素数断言（1 条）", lines, {"count": 1})
        result = extract_records(report, workspace, "V16 面转线几何类型读取", lines)
        if result:
            assert_true(report, "V16 面转线几何类型断言（Polyline）",
                        result.get("shapeType") == "Polyline", observedShapeType=result.get("shapeType"))


def engine_cases(report, workspace, fixtures):
    """GDAL 引擎用例：仅在指定解释器具备对应依赖时执行（默认沙箱解释器，可用 GIS_SANDBOX_GDAL_PYTHON 覆盖）。"""
    if not (HAVE_OSGEO or HAVE_RASTERIO):
        record_skip(report, "G1 GDAL 重投影", "环境缺少 osgeo/rasterio，跳过")
        record_skip(report, "G2 GDAL 栅格统计", "环境缺少 rasterio，跳过")
        return
    output = os.path.join(workspace, "landcover_gdal_utm.tif")
    if run_tool(report, workspace, "G1 GDAL 重投影到 EPSG:32651（执行）",
                {"engine": "gdal", "tool": "Warp", "source": fixtures["landcover"], "output": output,
                 "targetWkid": 32651, "overwrite": True}, python=GDAL_PY):
        # 校验仍走 ArcPy（沙箱主解释器），确认 GDAL/rasterio 产物能被 ArcGIS 正确识别。
        validate(report, workspace, "G1 GDAL 输出坐标系断言", output, {"wkid": 32651})
    if not HAVE_RASTERIO:
        record_skip(report, "G2 GDAL 栅格统计", "环境缺少 rasterio，跳过")
        return
    result, error = tool_call(workspace, {"engine": "gdal", "action": "statistics", "source": fixtures["landcover"]},
                              python=GDAL_PY)
    if error:
        record(report, "G2 GDAL 栅格统计", "failed", error=error)
    else:
        band = (result.get("bands") or [{}])[0]
        assert_true(report, "G2 GDAL 栅格统计断言（宽高 8、最小 1、最大 8）",
                    result.get("width") == 8 and result.get("height") == 8
                    and band.get("minimum") == 1 and band.get("maximum") == 8,
                    observed=dict(width=result.get("width"), height=result.get("height"),
                                  minimum=band.get("minimum"), maximum=band.get("maximum")))


def main():
    workspace = sys.argv[1] if len(sys.argv) > 1 else tempfile.mkdtemp(prefix="gis-sandbox-")
    if os.path.isdir(workspace):
        shutil.rmtree(workspace)
    os.makedirs(workspace)
    report = {"workspace": workspace, "worker": os.path.abspath(WORKER), "cases": []}
    try:
        fixtures = make_fixtures(workspace)
        print(u"fixture 已生成：" + safe_text(fixtures["landcover"]))
        # GIS_SANDBOX_ONLY=raster|vector|engine 可只跑某一组，便于快速回归。
        only = (os.environ.get("GIS_SANDBOX_ONLY") or "").strip().lower()
        if not only or only == "raster":
            raster_cases(report, workspace, fixtures)
        if not only or only == "vector":
            vector_cases(report, workspace, fixtures)
        if not only or only == "engine":
            engine_cases(report, workspace, fixtures)
    except Exception as error:
        import traceback
        record(report, "沙箱基础设施", "failed", error=str(error), trace=traceback.format_exc()[-1500:])

    cases = report["cases"]
    failed = [case for case in cases if case["status"] == "failed"]
    skipped = [case for case in cases if case["status"] == "skipped"]
    report["summary"] = {"total": len(cases), "passed": len(cases) - len(failed) - len(skipped),
                         "failed": len(failed), "skipped": len(skipped)}
    report_path = os.path.join(workspace, "sandbox_report.json")
    with open(report_path, "w") as handle:
        # 统一清洗为 unicode 后再序列化，规避 Python 2.7 的 GBK 字节串崩溃。
        handle.write(json.dumps(sanitize(report), indent=2, ensure_ascii=True))

    print("=" * 60)
    for case in cases:
        label = {"passed": u"PASS", "failed": u"FAIL", "skipped": u"SKIP"}[case["status"]]
        line = u"[%s] %s" % (label, case["case"])
        if case.get("error"):
            line += u" -- %s" % case["error"]
        if case.get("reason"):
            line += u" -- %s" % case["reason"]
        print(line)
    print("=" * 60)
    print(u"总计 %d 项：通过 %d，失败 %d，跳过 %d"
          % (report["summary"]["total"], report["summary"]["passed"],
             report["summary"]["failed"], report["summary"]["skipped"]))
    print(u"报告：" + safe_text(report_path))
    sys.exit(1 if failed else 0)


if __name__ == "__main__":
    main()
