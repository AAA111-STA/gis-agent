"""Data-derived publication chart specifications. No project names or example values are embedded."""
from __future__ import annotations
import hashlib
import math
from pathlib import Path
import numpy as np


def finite(values):
    out = np.asarray(values, dtype=np.float64).ravel()
    return out[np.isfinite(out)]


def number(value):
    return float(value) if value is not None and math.isfinite(float(value)) else None


def sample_indices(size, limit=2000):
    if size <= limit:
        return np.arange(size)
    return np.sort(np.random.default_rng(1729).choice(size, limit, replace=False))


def distribution_item(values, name, group=None, series=None, oids=None):
    values = finite(values)
    if not len(values):
        raise ValueError("该组没有有效数值。")
    q1, median, q3 = np.quantile(values, [.25, .5, .75])
    iqr = q3 - q1
    inside = values[(values >= q1 - 1.5 * iqr) & (values <= q3 + 1.5 * iqr)]
    outliers = values[(values < q1 - 1.5 * iqr) | (values > q3 + 1.5 * iqr)]
    density_values = values[sample_indices(len(values), 8192)]
    density = []
    if len(values) > 1 and np.ptp(values) > 0:
        from scipy.stats import gaussian_kde
        try:
            estimator = gaussian_kde(density_values)
            bandwidth = math.sqrt(float(estimator.covariance[0,0]))
            # Display the estimated tails, rather than cutting a positive density
            # at the observed min/max and producing the flat caps of cut=0.
            grid = np.linspace(float(values.min())-3*bandwidth, float(values.max())+3*bandwidth, 192)
            ys = estimator(grid)
            density = [[float(x), float(y)] for x, y in zip(grid, ys)]
        except np.linalg.LinAlgError:
            density = []
    return dict(name=str(name), group=str(group) if group is not None else "", series=str(series) if series is not None else str(name),
                n=int(len(values)), min=float(values.min()), max=float(values.max()), q1=float(q1), median=float(median), q3=float(q3),
                mean=float(values.mean()), std=float(values.std()), whiskerLow=float(inside.min()), whiskerHigh=float(inside.max()),
                outliers=outliers[sample_indices(len(outliers), 150)].tolist(), density=density, densitySampleCount=int(len(density_values)),
                densityTailRule="Gaussian KDE, observed range ± 3 bandwidths; whiskers remain observed Min–Max or Tukey fences",
                oids=list(oids or [])[:50000])


def spec(request, kind, charts, kpis, rows, columns, subtitle=""):
    return {"version": 2, "analysisType": kind, "title": str(request.get("title") or charts[0].get("title") or "统计分析"),
            "subtitle": subtitle, "layerName": request.get("layerName"), "kpis": kpis, "charts": charts,
            "table": {"columns": columns, "rows": rows}, "chartStyleVersion": 1}


def rows_columns(rows, keys):
    return [{"key": k, "label": label, "numeric": numeric} for k, label, numeric in keys]


def analyze_distribution_compare(request):
    field = str(request.get("valueField") or "value")
    group_field = request.get("groupField") or request.get("zoneField")
    series_field = request.get("seriesField")
    groups, ids = {}, {}
    if request.get("records") is not None:
        for row in request["records"]:
            try:
                value = float(row.get(field))
            except (ValueError, TypeError):
                continue
            if not math.isfinite(value):
                continue
            group = str(row.get(group_field, "未分组")) if group_field else ""
            series = str(row.get(series_field, "未分类")) if series_field else field
            key = (group, series)
            groups.setdefault(key, []).append(value)
            if row.get("_oid") is not None:
                ids.setdefault(key, []).append(row["_oid"])
    elif request.get("rasters"):
        import rasterio
        for i, path in enumerate(request["rasters"]):
            with rasterio.open(path) as ds:
                arr = ds.read(int(request.get("band") or 1), masked=True)
                label = (request.get("labels") or [])[i] if i < len(request.get("labels") or []) else Path(path).stem
                groups[(str(label), str(request.get("seriesLabel") or "分布"))] = finite(arr.compressed())
    else:
        raise ValueError("分布比较需要 records 与 valueField，或 rasters 数据路径。")
    if not groups:
        raise ValueError("没有可用于分布比较的有效数据。")
    if len(groups) > 60:
        raise ValueError("分组超过60组，请先筛选分组，避免图形无法辨读。")
    items = [distribution_item(v, k[1] if k[0] else k[1], k[0], k[1], ids.get(k)) for k, v in groups.items() if len(v)]
    title = str(request.get("title") or f"{field} 分组分布比较")
    charts = [dict(id="violin_box", type="violin_box", tabLabel="小提琴＋箱线图", title=title, yLabel=request.get("unit") or field, items=items),
              dict(id="group_box", type="scientific_box", tabLabel="箱线图", title=title, yLabel=request.get("unit") or field, items=items),
              dict(id="group_density", type="density", tabLabel="密度曲线", title=f"{field} 分布密度", xLabel=request.get("unit") or field, yLabel="密度", items=[dict(it,name=(it['group']+' · '+it['name']).strip(' ·')) for it in items]),
              dict(id="group_mean", type="bar", tabLabel="分组均值", title=f"{field} 分组均值", categories=[(it["group"]+" · "+it["name"]).strip(" ·") for it in items], series=[{"name": "均值", "values": [it["mean"] for it in items]}])]
    rows = [{k: it[k] for k in ["name", "group", "n", "mean", "std", "median", "q1", "q3", "min", "max"]} for it in items]
    result = spec(request, "distribution_compare", charts, [{"label": "分组数", "value": len(items)}, {"label": "有效样本", "value": sum(it["n"] for it in items)}], rows,
                  rows_columns(rows, [("group", "分组", False), ("name", "系列", False), ("n", "样本数", True), ("mean", "均值", True), ("median", "中位数", True), ("q1", "Q1", True), ("q3", "Q3", True), ("min", "最小值", True), ("max", "最大值", True)]),
                  "箱体为Q1–Q3；可选择Min–Max或1.5 IQR须线。密度估计使用每组至多8192个真实样本；统计量使用全部有效样本。")
    for chart in result["charts"]:
        if chart["type"] in ("violin_box","scientific_box"):
            chart["preferredStyle"]={"fontFamily":"Times New Roman","widthMm":100,"heightMm":90,"fontSize":6.5,"titleSize":8,"labelSize":7,"tickSize":6.5,"legendSize":6,"lineWidth":.7,"axisWidth":.6,"fillOpacity":.23,"violinWidth":.29,"boxWidth":.17,"fullFrame":True,"showSeriesLegend":False,"marginTopMm":12}
    return {"analysisType": "distribution_compare", "groupCount": len(items), "analyticsSpec": result}


def _raster_columns(request):
    import rasterio
    paths = request.get("rasters") or [request.get("rasterX"), request.get("rasterY")]
    if not paths or any(not p for p in paths):
        raise ValueError("请提供至少两个数值字段或已对齐的栅格。")
    arrays, labels, first = [], [], None
    for i, path in enumerate(paths):
        with rasterio.open(path) as ds:
            metadata = (ds.shape, ds.transform, ds.crs)
            if first is not None and (metadata[0] != first[0] or metadata[2] != first[2] or not metadata[1].almost_equals(first[1], precision=1e-9)):
                raise ValueError("相关分析要求栅格行列数、空间参考与像元网格完全对齐，请先重投影/对齐后再分析。")
            first = metadata
            values = np.asarray(ds.read(int(request.get("band") or 1), masked=True).astype(np.float64).filled(np.nan)).ravel()
            arrays.append(values)
            supplied = request.get("labels") or []
            label = supplied[i] if i < len(supplied) else (request.get("xField") if i == 0 else request.get("yField")) if len(paths) == 2 else None
            labels.append(str(label or Path(path).stem))
    if len(set(labels)) != len(labels):
        raise ValueError("变量名称重复，请通过 labels 为各个栅格设置唯一名称。")
    return labels, np.column_stack(arrays), [None] * len(arrays[0]), "aligned_raster_pixels"


def _numeric_columns(request):
    records = request.get("records")
    if records is None:
        return _raster_columns(request)
    fields = request.get("fields")
    if not fields:
        fields = [k for k in [request.get("xField"), request.get("yField")] if k]
    if not fields:
        fields = [k for k in dict.fromkeys(k for row in records for k in row) if not str(k).startswith("_") and any(isinstance(row.get(k), (int, float)) and not isinstance(row.get(k), bool) for row in records)]
    fields = list(dict.fromkeys(str(k) for k in fields))
    if not 2 <= len(fields) <= 30:
        raise ValueError("请选择2至30个数值变量进行相关分析。")
    values = np.full((len(records), len(fields)), np.nan, dtype=np.float64)
    for i, row in enumerate(records):
        for j, field in enumerate(fields):
            try:
                if row.get(field) is not None and not isinstance(row[field], bool):
                    values[i, j] = float(row[field])
            except (TypeError, ValueError, OverflowError):
                pass
    return fields, values, [row.get("_oid") for row in records], "same_record_pairs"


def correlation_arrays(values):
    from scipy.stats import rankdata
    p = values.shape[1]
    pearson, spearman, counts = [], [], []
    for i in range(p):
        pr, sr, ns = [], [], []
        for j in range(p):
            if j < i:
                pr.append(pearson[j][i]); sr.append(spearman[j][i]); ns.append(counts[j][i]); continue
            ok = np.isfinite(values[:, i]) & np.isfinite(values[:, j])
            x, y = values[ok, i], values[ok, j]; n = len(x); ns.append(n)
            if n < 3 or np.ptp(x) == 0 or np.ptp(y) == 0:
                pr.append(None); sr.append(None)
            else:
                pr.append(float(np.clip(np.corrcoef(x, y)[0, 1], -1, 1)))
                sr.append(float(np.clip(np.corrcoef(rankdata(x, method="average"), rankdata(y, method="average"))[0, 1], -1, 1)))
        pearson.append(pr); spearman.append(sr); counts.append(ns)
    return pearson, spearman, counts


def _pair_chart(fields, values, oids, i, j):
    ok = np.isfinite(values[:, i]) & np.isfinite(values[:, j]); selected = np.flatnonzero(ok)
    x, y = values[ok, i], values[ok, j]
    if len(x) < 3:
        return None
    indexes = sample_indices(len(x))
    points = [dict(x=float(x[k]), y=float(y[k]), oid=oids[int(selected[k])], label=str(oids[int(selected[k])] or int(selected[k])+1)) for k in indexes]
    regression = None; band = []
    if np.ptp(x) > 0:
        from scipy.stats import t
        slope, intercept = np.polyfit(x, y, 1); residual = y - (slope*x + intercept)
        regression = dict(slope=float(slope), intercept=float(intercept))
        xgrid = np.linspace(float(x.min()), float(x.max()), 60)
        sxx = float(np.sum((x-x.mean())**2))
        se = math.sqrt(float(np.sum(residual**2))/max(1, len(x)-2)); critical = float(t.ppf(.975, len(x)-2))
        band = [[float(a), float(slope*a+intercept-critical*se*math.sqrt(1/len(x)+(a-x.mean())**2/sxx)), float(slope*a+intercept+critical*se*math.sqrt(1/len(x)+(a-x.mean())**2/sxx))] for a in xgrid]
    bins, xe, ye = np.histogram2d(x, y, bins=32)
    return dict(id=f"pair_{i}_{j}", type="scientific_scatter", tabLabel=f"{fields[i]} × {fields[j]}", title=f"{fields[i]} 与 {fields[j]}", xLabel=fields[i], yLabel=fields[j], points=points,
                n=int(len(x)), displaySampleCount=len(points), line=regression, confidence=band, confidenceNote="95% OLS均值置信带；基于独立、同方差残差假设。",
                density={"counts": bins.T.astype(int).tolist(), "xEdges": xe.tolist(), "yEdges": ye.tolist()}, pair=[i, j])


def analyze_correlation(request):
    fields, values, oids, pairing = _numeric_columns(request)
    if not 2 <= len(fields) <= 30:
        raise ValueError("相关矩阵需要2至30个变量。")
    pr, sr, counts = correlation_arrays(values)
    pairs, rows = [], []
    # Scatter payloads are bounded; all matrix coefficients still use all valid paired values.
    for i in range(len(fields)):
        for j in range(i+1, len(fields)):
            rows.append(dict(x=fields[i], y=fields[j], pearson=pr[i][j], spearman=sr[i][j], n=counts[i][j]))
            if len(pairs) < 60:
                chart = _pair_chart(fields, values, oids, i, j)
                if chart:
                    chart.update(pearson=pr[i][j], spearman=sr[i][j]); pairs.append(chart)
    if not any(row["pearson"] is not None for row in rows):
        raise ValueError("没有足够的非恒定成对数据；相关系数需要至少3个有效配对样本，且两个变量均有变化。")
    matrix = dict(labels=fields, matrices={"pearson": pr, "spearman": sr}, counts=counts,
                  note="同一位置/记录成对筛选；Spearman并列值采用平均秩。未声明独立抽样，不提供推断性p值。", pairing=pairing)
    charts = [dict(id="correlation_3d", type="correlation3d", tabLabel="三维相关矩阵", title="变量相关性矩阵", **matrix),
              dict(id="correlation_2d", type="correlation_heatmap", tabLabel="相关热力图", title="变量相关性矩阵", **matrix)]
    if len(fields) == 2:
        charts = pairs + [dict(pairs[0], id="pair_density", type="density2d", tabLabel="二维密度图")] + charts
    else:
        charts += pairs[:1]
    result = spec(request, "correlation_matrix" if request.get("analysisType") == "correlation_matrix" else "spatial_regression", charts,
                  [{"label": "变量数", "value": len(fields)}, {"label": "首对 Pearson r", "value": pr[0][1]}, {"label": "首对 Spearman ρ", "value": sr[0][1]}, {"label": "首对有效样本 n", "value": counts[0][1]}], rows,
                  rows_columns(rows, [("x", "变量X", False), ("y", "变量Y", False), ("pearson", "Pearson r", True), ("spearman", "Spearman ρ", True), ("n", "有效配对n", True)]),
                  f"{len(fields)}个变量 · {len(values):,}条输入 · 各变量对分别剔除缺失值；散点最多显示2000个确定性随机样本。")
    result["pairCharts"] = pairs
    result["variables"] = fields
    fit=pairs[0].get("line") if pairs else None
    r2=pr[0][1]**2 if pr[0][1] is not None else None
    return {"analysisType": result["analysisType"], "fields": fields, "n": counts[0][1], "r": pr[0][1], "spearman": sr[0][1], "r2":r2,
            "slope":fit["slope"] if fit else None,"intercept":fit["intercept"] if fit else None,"pValue":None,"pairing": pairing, "analyticsSpec": result}


def _category_raster(request, ds, array):
    valid = ~np.ma.getmaskarray(array) & np.isfinite(np.asarray(array.data, dtype=np.float64))
    values = np.asarray(array.data)[valid]; classes, counts = np.unique(values, return_counts=True)
    if not len(classes):
        raise ValueError("分类栅格没有有效像元。")
    if len(classes) > 256:
        raise ValueError("分类超过256种，请检查数据含义，或选择连续数值分布。")
    names = {str(k): str(v) for k, v in (request.get("classNames") or {}).items()}
    unit = "像元"; areas = None
    if ds.crs and ds.crs.is_projected:
        factor = ds.crs.linear_units_factor[1]
        pixel_area = abs(ds.transform.a*ds.transform.e-ds.transform.b*ds.transform.d)*factor*factor/1e6
        areas = counts.astype(float)*pixel_area; unit = "km²"
    elif ds.crs and ds.crs.is_geographic and ds.transform.b == 0 and ds.transform.d == 0:
        from pyproj import CRS
        geod = CRS.from_wkt(ds.crs.to_wkt()).get_geod()
        weights = []
        for row in range(ds.height):
            x0, y0 = ds.transform*(0, row); x1, y1 = ds.transform*(1, row+1)
            weights.append(abs(geod.polygon_area_perimeter([x0,x1,x1,x0], [y0,y0,y1,y1])[0])/1e6)
        areas = np.array([np.dot(np.count_nonzero(valid & (array.data == c), axis=1), weights) for c in classes]); unit = "km²"
    total = float(areas.sum()) if areas is not None else float(counts.sum())
    rows = []
    for i, c in enumerate(classes):
        key = format(float(c), ".15g"); value = float(areas[i]) if areas is not None else int(counts[i])
        rows.append(dict(code=key, category=names.get(key, key), count=int(counts[i]), value=value, sharePct=value/total*100 if total else 0))
    rows.sort(key=lambda row: row["value"], reverse=True)
    items = [dict(name=row["category"], value=row["value"], percent=row["sharePct"]) for row in rows]
    title = str(request.get("title") or "分类栅格组成")
    charts = [dict(id="class_area", type="bar", tabLabel="面积排名" if areas is not None else "像元数排名", title=title, horizontal=True, categories=[r["category"] for r in rows], series=[dict(name=unit, values=[r["value"] for r in rows])]),
              dict(id="class_share", type="donut", tabLabel="类别占比", title=title, unit=unit, items=items),
              dict(id="class_tree", type="treemap", tabLabel="矩形树图", title=title, unit=unit, items=items),
              dict(id="class_stack", type="stackedbar", tabLabel="组成比例", title=title, items=items, unit=unit)]
    result = spec(request, "raster_distribution", charts, [{"label": "类别数量", "value": len(rows)}, {"label": "有效面积" if areas is not None else "有效像元", "value": f"{total:,.3f} {unit}"}, {"label": "主导类别", "value": rows[0]["category"]}, {"label": "主导占比", "value": f"{rows[0]['sharePct']:.2f}%"}], rows,
                  rows_columns(rows, [("code","类别编码",False),("category","类别名称",False),("count","像元数",True),("value",unit,True),("sharePct","占比(%)",True)]),
                  f"{ds.width} × {ds.height} · 有效像元{len(values):,} · NoData/无效{array.size-len(values):,} · 分类编码按类别解释；面积采用投影单位换算或椭球网格面积。")
    result["dataKind"] = "categorical"
    return {"analysisType": "raster_distribution", "dataKind": "categorical", "validPixels": len(values), "invalidPixels": int(array.size-len(values)), "classCount": len(rows), "analyticsSpec": result}


def analyze_raster_distribution(request):
    import rasterio
    with rasterio.open(request["source"]) as ds:
        band = int(request.get("band") or 1); array = ds.read(band, masked=True)
        kind = request.get("dataKind") or "auto"
        try:
            palette = bool(ds.colormap(band))
        except ValueError:
            palette = False
        if kind == "categorical" or (kind == "auto" and (request.get("classNames") or palette)):
            return _category_raster(request, ds, array)
        values = finite(array.compressed())
        if not len(values):
            raise ValueError("栅格波段不含有效像元。")
        item = distribution_item(values, str(request.get("valueLabel") or f"波段 {band}"))
        counts, edges = np.histogram(values, bins=min(100, max(5, int(request.get("bins") or 24))))
        rows = [dict(low=float(edges[i]), high=float(edges[i+1]), binRange=f"{edges[i]:.4g}–{edges[i+1]:.4g}", count=int(c), pct=float(c/len(values)*100), cumPct=float(np.sum(counts[:i+1])/len(values)*100)) for i,c in enumerate(counts)]
        label = str(request.get("unit") or item["name"]); title = str(request.get("title") or f"{item['name']} 数值分布")
        charts = [dict(id="histogram_cdf", type="scientific_histogram", tabLabel="直方图与CDF", title=title, xLabel=label, yLabel="像元数", edges=edges.tolist(), counts=counts.astype(int).tolist(), cdf=(np.cumsum(counts)/len(values)*100).tolist()),
                  dict(id="density", type="density", tabLabel="密度曲线", title=title, xLabel=label, yLabel="密度", items=[item]),
                  dict(id="violin_box", type="violin_box", tabLabel="小提琴＋箱线图", title=title, yLabel=label, items=[item]),
                  dict(id="quantile_box", type="scientific_box", tabLabel="箱线图", title=title, yLabel=label, items=[item])]
        result = spec(request,"raster_distribution",charts,[{"label":"最小值 / 最大值","value":f"{item['min']:.4g} / {item['max']:.4g}"},{"label":"均值 ± 标准差","value":f"{item['mean']:.4g} ± {item['std']:.4g}"},{"label":"中位数","value":item['median']},{"label":"有效像元","value":len(values)}],rows,
                      rows_columns(rows,[("binRange","区间",False),("count","像元数",True),("pct","比例(%)",True),("cumPct","累积(%)",True)]),f"{ds.width} × {ds.height} · 有效像元{len(values):,} · NoData/无效{array.size-len(values):,} · KDE最多8192样本，统计量与频数使用全部有效像元。")
        result["dataKind"]="continuous"
        return {"analysisType":"raster_distribution","dataKind":"continuous","validPixels":len(values),"invalidPixels":int(array.size-len(values)),"min":item['min'],"max":item['max'],"mean":item['mean'],"std":item['std'],"analyticsSpec":result}
