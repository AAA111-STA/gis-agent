# -*- coding: utf-8 -*-
"""Read-only dataset checks. Findings describe evidence, not scientific validity."""
from __future__ import print_function
import math
import os
import sys

if sys.version_info[0] == 2:
    try:
        reload(sys)
        sys.setdefaultencoding("utf-8")
    except Exception:
        pass


def finish(source, checks, details):
    failed = any(item['status'] == 'failed' for item in checks)
    review = any(item['status'] in ('review_required', 'unsupported') for item in checks)
    return dict(source=source, status='failed' if failed else 'review_required' if review else 'passed',
                checks=checks, details=details, scope='dataset integrity and requested constraints; not scientific correctness')


# 唯一值扫描上限：超过后放弃精确值域断言，避免大栅格把校验进程内存打爆。
VALUE_SCAN_LIMIT = 25000000


def is_finite_number(value):
    """Python 2.7 没有 math.isfinite，统一用 isinf/isnan 判断，避免 GDAL 校验路径直接崩溃。"""
    try:
        return value is not None and not math.isnan(value) and not math.isinf(value)
    except (TypeError, ValueError):
        return False


def as_value_list(value):
    """把 from/to 规范化为列表：标量、字符串或数组都能安全展开。"""
    if value is None:
        return []
    if isinstance(value, (list, tuple, set)):
        return list(value)
    return [value]


def mapping_pairs(mapping):
    before = as_value_list(mapping.get('from'))
    after = as_value_list(mapping.get('to'))
    if not before or not after or len(after) not in (1, len(before)):
        raise ValueError('mapping requires from values and one target or one target per input')
    if len(after) == 1:
        after = after * len(before)
    pairs = []
    seen = {}
    for old, new in zip(before, after):
        old = float(old)
        new = None if new is None or (isinstance(new, (str, type(u''))) and new.upper() in ('NODATA', 'NO DATA')) else float(new)
        if not is_finite_number(old) or (new is not None and not is_finite_number(new)):
            raise ValueError('mapping values must be finite numbers or NODATA targets')
        if old in seen and seen[old] != new:
            raise ValueError('mapping has conflicting targets for the same source value')
        seen[old] = new
        pairs.append((old, new))
    if mapping.get('unmapped', 'DATA').upper() not in ('DATA', 'NODATA'):
        raise ValueError('mapping.unmapped must be DATA or NODATA')
    return pairs


def mapping_window(original, original_valid, actual, actual_valid, pairs, unmapped):
    import numpy as np
    wanted = np.array(original, dtype='float64', copy=True)
    wanted_valid = original_valid.copy() if unmapped == 'DATA' else np.zeros(original.shape, dtype=bool)
    for old, new in pairs:
        match = original_valid & (original == old)
        wanted_valid[match] = new is not None
        if new is not None:
            wanted[match] = new
    wrong_mask = wanted_valid != actual_valid
    wrong_value = wanted_valid & actual_valid & (wanted != actual)
    return int(np.count_nonzero(wrong_mask | wrong_value)), int(original.size)


def mapping_quality(source, reference, mapping, engine='rasterio'):
    """Compare every cell, grid and NoData mask in bounded windows against the actual input."""
    import numpy as np
    if not reference:
        return [dict(name='reclass_mapping_cells', status='review_required', observed='actual input reference is required')]
    pairs = mapping_pairs(mapping)
    unmapped = mapping.get('unmapped', 'DATA').upper()
    tested, mismatches = 0, 0
    try:
        if engine == 'rasterio':
            import rasterio
            from rasterio.windows import Window
            with rasterio.open(source) as actual, rasterio.open(reference) as original:
                same_grid = (actual.width == original.width and actual.height == original.height and actual.count == original.count
                             and actual.crs == original.crs and actual.transform.almost_equals(original.transform, precision=1e-9))
                if not same_grid:
                    return [dict(name='reclass_mapping_grid', status='failed', observed='input/output grids or spatial references differ')]
                for row in range(0, actual.height, 512):
                    for col in range(0, actual.width, 512):
                        window = Window(col, row, min(512, actual.width-col), min(512, actual.height-row))
                        a, b = original.read(window=window, masked=True), actual.read(window=window, masked=True)
                        wrong, count = mapping_window(a.data, ~np.ma.getmaskarray(a) & np.isfinite(a.data), b.data,
                                                      ~np.ma.getmaskarray(b) & np.isfinite(b.data), pairs, unmapped)
                        tested += count; mismatches += wrong
        else:
            import arcpy
            actual, original = arcpy.Raster(source), arcpy.Raster(reference)
            def identity(raster):
                sr = raster.spatialReference
                return (raster.width, raster.height, raster.bandCount, raster.meanCellWidth, raster.meanCellHeight,
                        raster.extent.XMin, raster.extent.YMin, raster.extent.XMax, raster.extent.YMax,
                        sr.factoryCode if sr.factoryCode else sr.exportToString())
            if identity(actual) != identity(original):
                return [dict(name='reclass_mapping_grid', status='failed', observed='input/output grids or spatial references differ')]
            def validity(array, raster):
                mask = np.isfinite(array)
                nodata = raster.noDataValue
                if nodata is not None:
                    if isinstance(nodata, (list, tuple)):
                        nodata = np.array(nodata).reshape((-1, 1, 1))
                    mask &= array != nodata
                return mask
            for row in range(0, actual.height, 512):
                for col in range(0, actual.width, 512):
                    width, height = min(512, actual.width-col), min(512, actual.height-row)
                    corner = arcpy.Point(actual.extent.XMin + col * actual.meanCellWidth,
                                         actual.extent.YMax - (row+height) * actual.meanCellHeight)
                    a = arcpy.RasterToNumPyArray(original, corner, width, height)
                    b = arcpy.RasterToNumPyArray(actual, corner, width, height)
                    wrong, count = mapping_window(a, validity(a, original), b, validity(b, actual), pairs, unmapped)
                    tested += count; mismatches += wrong
        return [dict(name='reclass_mapping_cells', status='passed' if tested and mismatches == 0 else 'failed',
                     observed=dict(tested=tested, mismatches=mismatches), expected='all mapped cells, unmapped cells and NoData masks agree')]
    except Exception as error:
        return [dict(name='reclass_mapping_cells', status='review_required', observed='full comparison unavailable: %s' % error)]


def value_domain(expected):
    """解析值域断言，返回 (forbidden, present, allowed)；mapping 与显式列表等价。"""
    expected = expected or {}
    mapping = expected.get('mapping') or {}
    forbidden = set(float(value) for value in as_value_list(expected.get('forbiddenValues')))
    pairs = mapping_pairs(mapping) if mapping else []
    forbidden.update(old for old, new in pairs if old not in set(target for _, target in pairs if target is not None))
    present = set(float(value) for value in as_value_list(expected.get('presentValues')))
    allowed = set(float(value) for value in expected['allowedValues']) if expected.get('allowedValues') else None
    return forbidden, present, allowed


def value_checks(prefix, values, forbidden, present, allowed):
    """基于已收集到的值集合生成断言，供 Rasterio 与 ArcPy 两条校验路径共用。"""
    checks = []
    if forbidden:
        overlap = sorted(forbidden & values)
        checks.append(dict(name=prefix + 'forbidden_values', status='failed' if overlap else 'passed',
                           observed=overlap[:50], expected=sorted(forbidden)))
    if allowed is not None:
        unexpected = sorted(values - allowed)
        checks.append(dict(name=prefix + 'allowed_values', status='failed' if unexpected else 'passed',
                           observed=unexpected[:50], expected=sorted(allowed)[:50]))
    if present:
        missing = sorted(present - values)
        checks.append(dict(name=prefix + 'present_values', status='failed' if missing else 'passed',
                           observed=missing, expected=sorted(present)))
    return checks


def scan_raster_values(arcpy, source, desc, width, height):
    """读取像元并收集唯一值；超大或连续值栅格退化为 review，不静态放过。"""
    import numpy as np
    if width * height > VALUE_SCAN_LIMIT:
        return dict(values=None, validPixels=None,
                    note='raster exceeds %s pixels; exact value assertions skipped' % VALUE_SCAN_LIMIT)
    try:
        array = arcpy.RasterToNumPyArray(source)
    except Exception as error:
        return dict(values=None, validPixels=None, note='value scan failed: %s' % error)
    nodata = getattr(desc, 'noDataValue', None)
    bands = [array] if array.ndim == 2 else [array[index] for index in range(array.shape[0])]
    values, valid = set(), 0
    for band in bands:
        flat = band.ravel()
        if band.dtype.kind == 'f':
            mask = np.isfinite(flat)
            if is_finite_number(nodata):
                mask = mask & (flat != nodata)
            usable = flat[mask]
        elif is_finite_number(nodata):
            usable = flat[flat != nodata]
        else:
            usable = flat
        valid += int(usable.size)
        unique = np.unique(usable)
        if unique.size > 20000 or len(values) + unique.size > 20000:
            return dict(values=None, validPixels=valid,
                        note='distinct values exceed 20000; exact value assertions skipped')
        values.update(float(value) for value in unique)
    return dict(values=values, validPixels=valid, note=None)


def raster_quality(source, expected=None, reference=None, resampling=None):
    import numpy as np
    import rasterio
    from rasterio.warp import transform
    from rasterio.windows import Window
    expected = expected or {}
    checks = []

    # 值域断言：重分类/重设值类任务必须验证目标值真的生效，而不是只看 CRS 和像元数。
    forbidden, present, allowed = value_domain(expected)
    collect_values = bool(forbidden or present or allowed is not None)

    def check(name, okay, observed, wanted=None, warning=False):
        checks.append(dict(name=name, status='passed' if okay else 'review_required' if warning else 'failed',
                           observed=observed, expected=wanted))

    with rasterio.open(source) as dataset:
        wkid = dataset.crs.to_epsg() if dataset.crs else None
        check('readable_dimensions', dataset.width > 0 and dataset.height > 0 and dataset.count > 0,
              [dataset.width, dataset.height, dataset.count])
        bounds = list(dataset.bounds)
        check('finite_extent', all(is_finite_number(value) for value in bounds) and bounds[0] < bounds[2] and bounds[1] < bounds[3], bounds)
        check('spatial_reference', dataset.crs is not None, dataset.crs.to_string() if dataset.crs else None, warning=True)
        if expected.get('wkid') is not None:
            check('expected_wkid', wkid == int(expected['wkid']), wkid, int(expected['wkid']))
        if expected.get('width') is not None:
            check('expected_width', dataset.width == int(expected['width']), dataset.width, int(expected['width']))
        if expected.get('height') is not None:
            check('expected_height', dataset.height == int(expected['height']), dataset.height, int(expected['height']))
        if expected.get('extent') is not None:
            wanted = expected['extent']
            tolerance = float(expected.get('extentTolerance', max(dataset.res) * 1.01))
            check('expected_extent', len(wanted) == 4 and all(abs(a-b) <= tolerance for a, b in zip(bounds, wanted)), bounds, wanted)
        bands = []
        for band in dataset.indexes:
            count, invalid, lo, hi, mean, m2, zeros = 0, 0, None, None, 0.0, 0.0, 0
            unique_values, values_truncated = set(), False
            # Subdivide even a striped source; never allocate a full raster row/block.
            for row in range(0, dataset.height, 512):
                for col in range(0, dataset.width, 512):
                    window = Window(col, row, min(512, dataset.width-col), min(512, dataset.height-row))
                    chunk = dataset.read(band, window=window, masked=True)
                    values = chunk.compressed().astype('float64')
                    values = values[np.isfinite(values)]
                    invalid += chunk.size - len(values)
                    if not len(values):
                        continue
                    n, average = len(values), float(values.mean())
                    delta = average - mean
                    m2 += float(np.square(values-average).sum()) + delta*delta*count*n/(count+n)
                    mean += delta*n/(count+n)
                    count += n
                    zeros += int(np.count_nonzero(values == 0))
                    if collect_values and not values_truncated:
                        unique_values.update(float(value) for value in np.unique(values))
                        # 连续型浮点数据可能几乎每个像元都不同，超过上限后放弃精确集合，改为提示无法断言。
                        if len(unique_values) > 20000:
                            values_truncated = True
                            unique_values = set()
                    lo = min(lo, float(values.min())) if lo is not None else float(values.min())
                    hi = max(hi, float(values.max())) if hi is not None else float(values.max())
            stats = dict(band=band, validPixels=count, invalidPixels=invalid, zeroPixels=zeros,
                         minimum=lo, maximum=hi, mean=mean if count else None,
                         standardDeviation=math.sqrt(max(0.0, m2/count)) if count else None)
            bands.append(stats)
            check('band_%s_valid_pixels' % band, count >= int(expected.get('minValidPixels', 1)), count, int(expected.get('minValidPixels', 1)))
            if count and zeros == count and not expected.get('allowAllZero', False):
                check('band_%s_all_zero' % band, False, count, 'review whether zero is meaningful', warning=True)
            if expected.get('minimum') is not None and count:
                check('band_%s_minimum' % band, lo >= float(expected['minimum']), lo, expected['minimum'])
            if expected.get('maximum') is not None and count:
                check('band_%s_maximum' % band, hi <= float(expected['maximum']), hi, expected['maximum'])
            if collect_values:
                if values_truncated:
                    checks.append(dict(name='band_%s_value_domain' % band, status='review_required',
                                       observed='distinct values exceed 20000; exact value assertions skipped'))
                else:
                    checks.extend(value_checks('band_%s_' % band, unique_values, forbidden, present, allowed))
            if expected.get('validPixels') is not None:
                check('band_%s_expected_valid_pixels' % band, count == int(expected['validPixels']), count, int(expected['validPixels']))
            if expected.get('maxValidPixels') is not None:
                check('band_%s_max_valid_pixels' % band, count <= int(expected['maxValidPixels']), count, int(expected['maxValidPixels']))
        sample = dict(method='none', tested=0, mismatches=0)
        if reference and resampling in ('near', 'nearest', 'NEAREST'):
            with rasterio.open(reference) as original:
                if original.crs is not None and dataset.crs is not None:
                    sample['method'] = 'inverse-coordinate nearest-cell comparison, up to 121 positions per band'
                    xs, ys, cells = [], [], []
                    for row in sorted(set(int(i*(dataset.height-1)/10) for i in range(11))):
                        for col in sorted(set(int(i*(dataset.width-1)/10) for i in range(11))):
                            x, y = dataset.xy(row, col)
                            xs.append(x); ys.append(y); cells.append((row, col))
                    xs, ys = transform(dataset.crs, original.crs, xs, ys)
                    for (row, col), x, y in zip(cells, xs, ys):
                        r, c = original.index(x, y)
                        if r < 0 or c < 0 or r >= original.height or c >= original.width:
                            continue
                        actual = dataset.read(window=Window(col, row, 1, 1), masked=True)[:, 0, 0]
                        wanted = original.read(window=Window(c, r, 1, 1), masked=True)[:, 0, 0]
                        for a, b in zip(actual, wanted):
                            if np.ma.is_masked(a) or np.ma.is_masked(b) or not np.isfinite(a) or not np.isfinite(b):
                                continue
                            sample['tested'] += 1
                            if not np.isclose(a, b, rtol=1e-6, atol=1e-6):
                                sample['mismatches'] += 1
                    if sample['tested']:
                        check('nearest_value_samples', sample['mismatches'] == 0, sample, 'sampled values match input cells')
                    else:
                        checks.append(dict(name='nearest_value_samples', status='review_required', observed='no comparable valid samples'))
                else:
                    checks.append(dict(name='nearest_value_samples', status='unsupported', observed='missing input/output CRS'))
        elif reference and resampling and resampling.lower() in ('bilinear', 'cubic'):
            from rasterio.warp import reproject, Resampling
            sample['method'] = 'independent small-window reproject using GDAL, same library rather than independent numerical engine'
            with rasterio.open(reference) as original:
                if original.crs is None or dataset.crs is None:
                    checks.append(dict(name='value_sampling', status='unsupported', observed='missing CRS'))
                else:
                    method = getattr(Resampling, resampling.lower())
                    for row in sorted(set(int(i*(dataset.height-1)/4) for i in range(5))):
                        for col in sorted(set(int(i*(dataset.width-1)/4) for i in range(5))):
                            window = Window(col, row, 1, 1)
                            actual = dataset.read(window=window, masked=True)[:, 0, 0]
                            for band in original.indexes:
                                if band > len(actual) or np.ma.is_masked(actual[band-1]):
                                    continue
                                tile = np.full((1,1), np.nan, dtype='float64')
                                reproject(rasterio.band(original, band), tile, src_transform=original.transform, src_crs=original.crs,
                                          dst_transform=dataset.window_transform(window), dst_crs=dataset.crs,
                                          resampling=method, dst_nodata=np.nan)
                                if not np.isfinite(tile[0,0]):
                                    continue
                                sample['tested'] += 1
                                tolerance = 1.01 if np.issubdtype(np.dtype(dataset.dtypes[band-1]), np.integer) else 1e-4
                                if not np.isclose(actual[band-1], tile[0,0], rtol=1e-4, atol=tolerance):
                                    sample['mismatches'] += 1
                    if sample['tested']:
                        check('interpolated_value_samples', sample['mismatches'] == 0, sample, 'independent window calculations agree')
                    else:
                        checks.append(dict(name='value_sampling', status='review_required', observed='no comparable valid samples'))
        elif reference and not expected.get('mapping'):
            checks.append(dict(name='value_sampling', status='unsupported', observed='unsupported comparison method'))
        details = dict(type='raster', width=dataset.width, height=dataset.height, bands=bands, extent=bounds,
                       resolution=list(dataset.res), crs=dataset.crs.to_string() if dataset.crs else None, wkid=wkid,
                       unit='degree' if dataset.crs and dataset.crs.is_geographic else dataset.crs.linear_units if dataset.crs else None,
                       nodata=dataset.nodata if dataset.nodata is None or is_finite_number(dataset.nodata) else str(dataset.nodata),
                       exactFullRasterStatistics=True, sample=sample,
                       engine='Rasterio %s / GDAL %s / Python %s' % (rasterio.__version__, rasterio.__gdal_version__, sys.version.split()[0]))
    if expected.get('mapping'):
        checks.extend(mapping_quality(source, reference, expected['mapping']))
    return finish(source, checks, details)


def arcpy_quality(source, expected=None, geometry=False, reference=None):
    import arcpy
    mapping_reference = reference
    expected = expected or {}
    if not arcpy.Exists(source):
        return finish(source, [dict(name='readable', status='failed', observed='dataset not found')], {})
    desc = arcpy.Describe(source)
    if 'raster' in desc.dataType.lower():
        try:
            arcpy.CalculateStatistics_management(source)
        except Exception:
            pass
        width = int(arcpy.GetRasterProperties_management(source, 'COLUMNCOUNT').getOutput(0))
        height = int(arcpy.GetRasterProperties_management(source, 'ROWCOUNT').getOutput(0))
        band_count = int(arcpy.GetRasterProperties_management(source, 'BANDCOUNT').getOutput(0))
        minimum, maximum, mean, std = None, None, None, None
        stats_ok = False
        try:
            minimum = float(arcpy.GetRasterProperties_management(source, 'MINIMUM').getOutput(0))
            maximum = float(arcpy.GetRasterProperties_management(source, 'MAXIMUM').getOutput(0))
            mean = float(arcpy.GetRasterProperties_management(source, 'MEAN').getOutput(0))
            std = float(arcpy.GetRasterProperties_management(source, 'STD').getOutput(0))
            is_finite = lambda val: val is not None and (not math.isnan(val)) and (not math.isinf(val))
            stats_ok = is_finite(minimum) and is_finite(maximum)
        except Exception:
            stats_ok = False
        reference = getattr(desc, 'spatialReference', None)
        wkid = reference.factoryCode if reference else None
        extent = getattr(desc, 'extent', None)
        ext = [extent.XMin, extent.YMin, extent.XMax, extent.YMax] if extent else None
        is_finite = lambda val: val is not None and (not math.isnan(val)) and (not math.isinf(val))
        checks = [
            dict(name='readable_dimensions', status='passed' if width > 0 and height > 0 and band_count > 0 else 'failed', observed=[width, height, band_count]),
            dict(name='finite_extent', status='passed' if ext and all(is_finite(v) for v in ext) else 'failed', observed=ext),
            dict(name='spatial_reference', status='review_required' if (not reference or reference.type == 'Unknown') else 'passed', observed=reference.name if reference else None),
            dict(name='band_statistics', status='passed' if stats_ok else 'review_required', observed=dict(minimum=minimum, maximum=maximum, mean=mean, standardDeviation=std)),
        ]
        if expected.get('wkid') is not None:
            checks.append(dict(name='expected_wkid', status='passed' if wkid == int(expected['wkid']) else 'failed', observed=wkid, expected=int(expected['wkid'])))
        if expected.get('width') is not None:
            checks.append(dict(name='expected_width', status='passed' if width == int(expected['width']) else 'failed', observed=width, expected=int(expected['width'])))
        if expected.get('height') is not None:
            checks.append(dict(name='expected_height', status='passed' if height == int(expected['height']) else 'failed', observed=height, expected=int(expected['height'])))
        if expected.get('minimum') is not None and stats_ok:
            checks.append(dict(name='expected_minimum', status='passed' if minimum >= float(expected['minimum']) else 'failed', observed=minimum, expected=expected['minimum']))
        if expected.get('maximum') is not None and stats_ok:
            checks.append(dict(name='expected_maximum', status='passed' if maximum <= float(expected['maximum']) else 'failed', observed=maximum, expected=expected['maximum']))
        # 值域/有效像元断言：只有统计出真实唯一值，才能证明重分类/重设值确实生效。
        forbidden, present, allowed = value_domain(expected)
        wants_pixels = expected.get('minValidPixels') is not None or expected.get('maxValidPixels') is not None
        scan = None
        if forbidden or present or allowed is not None or expected.get('validPixels') is not None or wants_pixels:
            scan = scan_raster_values(arcpy, source, desc, width, height)
            if scan.get('values') is None:
                if forbidden or present or allowed is not None:
                    checks.append(dict(name='band_1_value_domain', status='review_required', observed=scan.get('note')))
            else:
                checks.extend(value_checks('band_1_', scan['values'], forbidden, present, allowed))
            if expected.get('validPixels') is not None and scan.get('validPixels') is not None:
                checks.append(dict(name='band_1_expected_valid_pixels',
                                   status='passed' if scan['validPixels'] == int(expected['validPixels']) else 'failed',
                                   observed=scan['validPixels'], expected=int(expected['validPixels'])))
            if wants_pixels:
                valid_pixels = scan.get('validPixels')
                if valid_pixels is None:
                    # 无法计数时显式要求人工复核，避免“断言没执行却显示通过”。
                    checks.append(dict(name='band_1_valid_pixels', status='review_required', observed=scan.get('note')))
                else:
                    if expected.get('minValidPixels') is not None:
                        checks.append(dict(name='band_1_min_valid_pixels',
                                           status='passed' if valid_pixels >= int(expected['minValidPixels']) else 'failed',
                                           observed=valid_pixels, expected=int(expected['minValidPixels'])))
                    if expected.get('maxValidPixels') is not None:
                        checks.append(dict(name='band_1_max_valid_pixels',
                                           status='passed' if valid_pixels <= int(expected['maxValidPixels']) else 'failed',
                                           observed=valid_pixels, expected=int(expected['maxValidPixels'])))
        details = dict(type='raster', dataType=desc.dataType, source=getattr(desc, 'catalogPath', source),
                       width=width, height=height, bandCount=band_count, extent=ext, wkid=wkid,
                       spatialReference=(dict(name=reference.name, wkid=wkid, type=reference.type) if reference else None),
                       bands=[dict(band=1, minimum=minimum, maximum=maximum, mean=mean, standardDeviation=std)],
                       engine=arcpy.GetInstallInfo())
        if scan is not None:
            details['validPixels'] = scan.get('validPixels')
            if scan.get('values') is not None:
                details['valueDomain'] = sorted(scan['values'])[:50]
        if expected.get('mapping'):
            checks.extend(mapping_quality(source, mapping_reference, expected['mapping'], engine='arcpy'))
        return finish(source, checks, details)
    if desc.dataType == 'File' or (not hasattr(desc, 'OIDFieldName') and os.path.isfile(source)):
        size = os.path.getsize(source) if os.path.isfile(source) else 0
        return finish(source, [dict(name='readable_file', status='passed' if size > 0 else 'review_required', observed=size)],
                      dict(type='File', dataType=desc.dataType, source=source, sizeBytes=size))
    if not hasattr(desc, 'OIDFieldName'):
        return finish(source, [dict(name='dataset_type', status='unsupported', observed=desc.dataType)], dict(type=desc.dataType))
    checks = [dict(name='readable', status='passed', observed=desc.dataType)]
    details = dict(type=desc.dataType, source=getattr(desc, 'catalogPath', source), engine=arcpy.GetInstallInfo())
    reference = getattr(desc, 'spatialReference', None)
    if reference:
        checks.append(dict(name='spatial_reference', status='review_required' if reference.type == 'Unknown' else 'passed', observed=reference.name))
        details['spatialReference'] = dict(name=reference.name, wkid=reference.factoryCode, type=reference.type,
                                         unit=reference.linearUnitName if reference.type == 'Projected' else reference.angularUnitName)
        if expected.get('wkid') is not None:
            checks.append(dict(name='expected_wkid', status='passed' if reference.factoryCode == int(expected['wkid']) else 'failed', observed=reference.factoryCode, expected=int(expected['wkid'])))
    extent = getattr(desc, 'extent', None)
    if extent:
        details['extent'] = [extent.XMin, extent.YMin, extent.XMax, extent.YMax]
        checks.append(dict(name='finite_extent', status='passed' if all(not math.isnan(value) and not math.isinf(value) for value in details['extent']) else 'failed', observed=details['extent']))
    if hasattr(desc, 'OIDFieldName'):
        count = int(arcpy.GetCount_management(source).getOutput(0))
        details['featureOrRowCount'] = count
        minimum = int(expected.get('minCount', 0))
        checks.append(dict(name='row_count', status='passed' if count >= minimum else 'failed', observed=count, expected=minimum))
        if count == 0 and minimum == 0 and expected.get('count') != 0:
            checks.append(dict(name='empty_dataset', status='review_required', observed=0))
        if expected.get('minCount') is not None:
            checks.append(dict(name='min_count', status='passed' if count >= int(expected['minCount']) else 'failed', observed=count, expected=int(expected['minCount'])))
        if expected.get('maxCount') is not None:
            checks.append(dict(name='max_count', status='passed' if count <= int(expected['maxCount']) else 'failed', observed=count, expected=int(expected['maxCount'])))
        if expected.get('count') is not None:
            checks.append(dict(name='expected_count', status='passed' if count == int(expected['count']) else 'failed', observed=count, expected=int(expected['count'])))
    if geometry and hasattr(desc, 'shapeType'):
        temporary = 'in_memory/gis_agent_geometry'
        try:
            arcpy.CheckGeometry_management(source, temporary)
            problems = int(arcpy.GetCount_management(temporary).getOutput(0))
            checks.append(dict(name='geometry_problems', status='passed' if problems == 0 else 'failed', observed=problems))
        finally:
            if arcpy.Exists(temporary):
                arcpy.Delete_management(temporary)
    return finish(source, checks, details)
