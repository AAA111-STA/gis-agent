"""Statistical GIS & Remote Sensing analytics engine running in Python 3 (NumPy + Rasterio).

Generates compact model-facing summaries alongside structured `analyticsSpec` payloads
for the floating interactive WebView2 visualization dashboard (Sankey, Chord, Heatmap,
Histogram+CDF, Grouped/Sorted Bar, Radar, Scatter+Regression/Moran, Boxplot, Donut,
Treemap, Profile, MK Time-Series, Lorenz/Gini, Spectral/Confusion Matrix, Ripley L(d), Rose).
"""
from __future__ import annotations

import math
from typing import Any, Dict, List, Optional, Tuple
import numpy as np


def _round(value: Any, digits: int = 4) -> Any:
    if value is None:
        return None
    if isinstance(value, (np.floating, float)):
        v = float(value)
        if not math.isfinite(v):
            return None
        return round(v, digits)
    if isinstance(value, (np.integer, int)):
        return int(value)
    return value


def _normal_cdf(x: float) -> float:
    return 0.5 * (1.0 + math.erf(x / math.sqrt(2.0)))


def _two_tail_p(z: float) -> float:
    if not math.isfinite(z):
        return 1.0
    return max(0.0, min(1.0, 2.0 * (1.0 - _normal_cdf(abs(z)))))


def _read_raster_band(path: str, band: int = 1):
    import rasterio
    with rasterio.open(path) as ds:
        arr = ds.read(band, masked=True)
        return arr, ds.profile, ds.bounds, ds.res, ds.crs


def _aligned_pixel_area(ds_res, crs) -> Tuple[float, str]:
    rx, ry = abs(float(ds_res[0])), abs(float(ds_res[1]))
    if crs is not None and not crs.is_geographic:
        unit = (crs.linear_units or "m").lower()
        area = rx * ry
        if "meter" in unit or unit == "m":
            if area >= 10000:
                return area / 10000.0, "ha"
            return area, "m²"
        return area, unit + "²"
    return rx * ry, "deg²"


def _spec(
    title: str,
    subtitle: str,
    analysis_type: str,
    kpis: List[Dict[str, Any]],
    charts: List[Dict[str, Any]],
    table: Optional[Dict[str, Any]] = None,
    layer_name: Optional[str] = None,
) -> Dict[str, Any]:
    return {
        "version": 1,
        "analysisType": analysis_type,
        "title": title,
        "subtitle": subtitle,
        "layerName": layer_name,
        "kpis": kpis,
        "charts": charts,
        "table": table or {"columns": [], "rows": []},
    }


def _ccl_4_labels(mask: np.ndarray) -> Tuple[np.ndarray, int]:
    """Fast pure-NumPy two-pass 4-connected component labeling with union-find."""
    h, w = mask.shape
    labels = np.zeros((h, w), dtype=np.int32)
    parent = [0]
    next_label = 1
    for r in range(h):
        row = mask[r]
        if not np.any(row):
            continue
        prev = labels[r - 1] if r > 0 else None
        left_lbl = 0
        for c in range(w):
            if not row[c]:
                left_lbl = 0
                continue
            up_lbl = int(prev[c]) if prev is not None else 0
            if left_lbl == 0 and up_lbl == 0:
                lbl = next_label
                parent.append(lbl)
                next_label += 1
            elif left_lbl != 0 and up_lbl == 0:
                lbl = left_lbl
            elif left_lbl == 0 and up_lbl != 0:
                lbl = up_lbl
            else:
                lbl = min(left_lbl, up_lbl)
                # Union
                a, b = left_lbl, up_lbl
                while parent[a] != a:
                    a = parent[a]
                while parent[b] != b:
                    b = parent[b]
                if a != b:
                    root = min(a, b)
                    parent[a] = root
                    parent[b] = root
                lbl = min(a, b)
            labels[r, c] = lbl
            left_lbl = lbl
    # Path compression
    remap = np.zeros(next_label, dtype=np.int32)
    final_id = 0
    canon_map: Dict[int, int] = {}
    for i in range(1, next_label):
        root = i
        while parent[root] != root:
            root = parent[root]
        if root not in canon_map:
            final_id += 1
            canon_map[root] = final_id
        remap[i] = canon_map[root]
    return remap[labels], final_id


def analyze_land_use_matrix(req: Dict[str, Any]) -> Dict[str, Any]:
    class_names = {str(k): str(v) for k, v in (req.get("classNames") or {}).items()}
    period_a = str(req.get("periodALabel") or "初期")
    period_b = str(req.get("periodBLabel") or "末期")
    unit = str(req.get("unit") or "ha")
    pair_values: Dict[Tuple[str, str], float] = {}
    pair_counts: Dict[Tuple[str, str], int] = {}

    if req.get("records"):
        for rec in req["records"]:
            ca = class_names.get(str(rec["fromClass"]), str(rec["fromClass"]))
            cb = class_names.get(str(rec["toClass"]), str(rec["toClass"]))
            val = float(rec.get("value") or 0.0)
            if val <= 0 and rec.get("count", 0) <= 0:
                continue
            pair_values[(ca, cb)] = pair_values.get((ca, cb), 0.0) + val
            pair_counts[(ca, cb)] = pair_counts.get((ca, cb), 0) + int(rec.get("count") or 1)
    else:
        import rasterio
        raster_a = req["rasterA"]
        raster_b = req["rasterB"]
        with rasterio.open(raster_a) as da, rasterio.open(raster_b) as db:
            if da.shape != db.shape:
                raise ValueError(f"两期栅格行列数不一致 ({da.shape} vs {db.shape})，请先重采样并对齐像元网格后再统计。")
            cell_area, auto_unit = _aligned_pixel_area(da.res, da.crs)
            if not req.get("unit"):
                unit = auto_unit
            for _, window in da.block_windows(1):
                a_blk = da.read(1, window=window, masked=True)
                b_blk = db.read(1, window=window, masked=True)
                valid = (~np.ma.getmaskarray(a_blk)) & (~np.ma.getmaskarray(b_blk))
                if not np.any(valid):
                    continue
                av = np.asarray(a_blk.data[valid], dtype=np.int64)
                bv = np.asarray(b_blk.data[valid], dtype=np.int64)
                ua = np.unique(av)
                ub = np.unique(bv)
                for va in ua:
                    ca = class_names.get(str(int(va)), str(int(va)))
                    ma = av == va
                    for vb in ub:
                        cnt = int(np.count_nonzero(ma & (bv == vb)))
                        if cnt <= 0:
                            continue
                        cb = class_names.get(str(int(vb)), str(int(vb)))
                        key = (ca, cb)
                        pair_values[key] = pair_values.get(key, 0.0) + cnt * cell_area
                        pair_counts[key] = pair_counts.get(key, 0) + cnt

    classes = sorted({c for pair in pair_values for c in pair})
    if not classes:
        raise ValueError("未检测到有效的转移记录或重合像元。")

    n = len(classes)
    idx_map = {c: i for i, c in enumerate(classes)}
    mat = np.zeros((n, n), dtype=np.float64)
    for (ca, cb), val in pair_values.items():
        mat[idx_map[ca], idx_map[cb]] = val

    total_area = float(mat.sum())
    unchanged = float(np.trace(mat))
    changed = max(0.0, total_area - unchanged)
    change_pct = (changed / total_area * 100.0) if total_area > 0 else 0.0

    # Build Sankey links & nodes (left: T1, right: T2)
    sankey_nodes = [{"id": f"A:{c}", "name": f"{c} ({period_a})", "group": c} for c in classes] + [
        {"id": f"B:{c}", "name": f"{c} ({period_b})", "group": c} for c in classes
    ]
    sankey_links = []
    chord_links = []
    table_rows = []
    top_changes = []
    for i, ca in enumerate(classes):
        row_sum = float(mat[i].sum())
        for j, cb in enumerate(classes):
            val = float(mat[i, j])
            if val <= 0:
                continue
            pct_total = val / total_area * 100.0 if total_area > 0 else 0.0
            pct_from = val / row_sum * 100.0 if row_sum > 0 else 0.0
            where_hint = None
            if req.get("fieldA") and req.get("fieldB"):
                where_hint = f"{req['fieldA']} = '{ca}' AND {req['fieldB']} = '{cb}'"
            sankey_links.append({
                "source": f"A:{ca}",
                "target": f"B:{cb}",
                "fromLabel": ca,
                "toLabel": cb,
                "value": _round(val, 4),
                "percent": _round(pct_total, 2),
                "fromPercent": _round(pct_from, 2),
                "where": where_hint,
            })
            chord_links.append({"source": ca, "target": cb, "value": _round(val, 4), "where": where_hint})
            if ca != cb:
                top_changes.append((val, ca, cb, pct_total))
            table_rows.append({
                "fromClass": ca,
                "toClass": cb,
                "value": _round(val, 4),
                "sharePct": _round(pct_total, 2),
                "outflowPct": _round(pct_from, 2),
                "status": "保持不变" if ca == cb else "转出变化",
                "_where": where_hint,
            })

    top_changes.sort(reverse=True)
    sankey_links.sort(key=lambda item: item["value"], reverse=True)
    table_rows.sort(key=lambda r: r["value"], reverse=True)

    # Class net summary rows
    net_summary = []
    for i, c in enumerate(classes):
        initial = float(mat[i, :].sum())
        final = float(mat[:, i].sum())
        stay = float(mat[i, i])
        net = final - initial
        net_summary.append({
            "className": c,
            "initial": _round(initial, 4),
            "final": _round(final, 4),
            "unchanged": _round(stay, 4),
            "loss": _round(initial - stay, 4),
            "gain": _round(final - stay, 4),
            "netChange": _round(net, 4),
        })

    heatmap_matrix = [[_round(float(mat[i, j]), 4) for j in range(n)] for i in range(n)]
    top_flow_str = f"{top_changes[0][1]} → {top_changes[0][2]} ({_round(top_changes[0][0], 2)} {unit})" if top_changes else "无明显转移"

    spec = _spec(
        title=str(req.get("title") or f"土地利用转移矩阵 ({period_a} → {period_b})"),
        subtitle=f"共 {n} 个地类 · 单位：{unit} · 总面积 {_round(total_area, 2)}",
        analysis_type="land_use_matrix",
        layer_name=req.get("layerName"),
        kpis=[
            {"label": f"总研究面积 ({unit})", "value": _round(total_area, 2)},
            {"label": f"发生转移面积 ({unit})", "value": _round(changed, 2)},
            {"label": "综合转移比例", "value": f"{_round(change_pct, 2)}%"},
            {"label": "最大主导流向", "value": top_flow_str},
        ],
        charts=[
            {
                "id": "sankey",
                "tabLabel": "桑基图 (Sankey)",
                "type": "sankey",
                "title": f"{period_a} → {period_b} 地类流转桑基图",
                "unit": unit,
                "nodes": sankey_nodes,
                "links": sankey_links,
            },
            {
                "id": "chord",
                "tabLabel": "弦图 (Chord)",
                "type": "chord",
                "title": "地类流转弦图 (仅展示流转关系)",
                "unit": unit,
                "nodes": [{"name": c} for c in classes],
                "links": [l for l in chord_links if l["source"] != l["target"]] or chord_links,
            },
            {
                "id": "heatmap",
                "tabLabel": "转移矩阵热力图",
                "type": "heatmap",
                "title": f"转移矩阵热力图 (行: {period_a}, 列: {period_b})",
                "unit": unit,
                "xLabels": classes,
                "yLabels": classes,
                "matrix": heatmap_matrix,
            },
            {
                "id": "netbar",
                "tabLabel": "各用地净增减对比",
                "type": "bar",
                "title": f"各地类初期 vs 末期对比 ({unit})",
                "unit": unit,
                "categories": classes,
                "series": [
                    {"name": period_a, "values": [r["initial"] for r in net_summary]},
                    {"name": period_b, "nameLabel": period_b, "values": [r["final"] for r in net_summary]},
                ],
            },
        ],
        table={
            "columns": [
                {"key": "fromClass", "label": f"{period_a}地类"},
                {"key": "toClass", "label": f"{period_b}地类"},
                {"key": "value", "label": f"转移面积 ({unit})", "numeric": True},
                {"key": "sharePct", "label": "占总面积 (%)", "numeric": True},
                {"key": "outflowPct", "label": "占转出类 (%)", "numeric": True},
                {"key": "status", "label": "状态"},
            ],
            "rows": table_rows[:300],
        },
    )
    return {
        "analysisType": "land_use_matrix",
        "unit": unit,
        "classes": classes,
        "totalArea": _round(total_area, 4),
        "changedArea": _round(changed, 4),
        "changePercent": _round(change_pct, 2),
        "topTransitions": [dict(fromClass=a, toClass=b, value=_round(v, 4), sharePct=_round(p, 2)) for v, a, b, p in top_changes[:10]],
        "classSummary": net_summary,
        "analyticsSpec": spec,
    }


def analyze_raster_distribution(req: Dict[str, Any]) -> Dict[str, Any]:
    import rasterio
    source = req["source"]
    band = int(req.get("band") or 1)
    bins = min(64, max(8, int(req.get("bins") or 24)))
    with rasterio.open(source) as ds:
        samples = []
        valid_count = 0
        invalid_count = 0
        for _, window in ds.block_windows(band):
            blk = ds.read(band, window=window, masked=True)
            vals = blk.compressed().astype(np.float64)
            vals = vals[np.isfinite(vals)]
            invalid_count += int(blk.size - len(vals))
            valid_count += int(len(vals))
            if len(vals):
                samples.append(vals)
        if not samples:
            raise ValueError("栅格波段不含有效像元。")
        all_vals = np.concatenate(samples) if len(samples) > 1 else samples[0]
        vmin, vmax = float(all_vals.min()), float(all_vals.max())
        mean = float(all_vals.mean())
        std = float(all_vals.std())
        q05, q25, median, q75, q95 = [float(x) for x in np.percentile(all_vals, [5, 25, 50, 75, 95])]
        if vmax == vmin:
            counts = np.array([len(all_vals)], dtype=np.int64)
            edges = np.array([vmin, vmin + 1.0])
        else:
            counts, edges = np.histogram(all_vals, bins=bins)
        cum_pct = np.cumsum(counts) / float(len(all_vals)) * 100.0
        labels = [f"{_round(edges[i], 2)}~{_round(edges[i+1], 2)}" for i in range(len(counts))]
        rows = [
            {
                "binRange": labels[i],
                "low": _round(edges[i], 4),
                "high": _round(edges[i + 1], 4),
                "count": int(counts[i]),
                "pct": _round(counts[i] / float(len(all_vals)) * 100.0, 2),
                "cumPct": _round(cum_pct[i], 2),
            }
            for i in range(len(counts))
        ]
        spec = _spec(
            title=str(req.get("title") or f"栅格像元分布统计 (波段 {band})"),
            subtitle=f"{ds.width} × {ds.height} 像元 · 有效像元 {valid_count:,} · 无效 {invalid_count:,}",
            analysis_type="raster_distribution",
            layer_name=req.get("layerName"),
            kpis=[
                {"label": "最小值 / 最大值", "value": f"{_round(vmin, 2)} / {_round(vmax, 2)}"},
                {"label": "均值 ± 标准差", "value": f"{_round(mean, 2)} ± {_round(std, 2)}"},
                {"label": "中位数 (P50)", "value": _round(median, 2)},
                {"label": "四分位距 (Q25~Q75)", "value": f"{_round(q25, 2)} ~ {_round(q75, 2)}"},
            ],
            charts=[
                {
                    "id": "histogram_cdf",
                    "tabLabel": "直方图与累积曲线 (CDF)",
                    "type": "histogram",
                    "title": "像元频数直方图与累积百分比分布",
                    "categories": labels,
                    "counts": [int(c) for c in counts],
                    "cdf": [_round(float(x), 2) for x in cum_pct],
                    "mean": _round(mean, 3),
                    "median": _round(median, 3),
                },
                {
                    "id": "quantile_box",
                    "tabLabel": "分位数箱线特征",
                    "type": "boxplot",
                    "title": f"像元分布分位数 (P5={_round(q05,2)}, P95={_round(q95,2)})",
                    "items": [{"name": f"波段 {band}", "min": _round(vmin, 3), "q1": _round(q25, 3), "median": _round(median, 3), "q3": _round(q75, 3), "max": _round(vmax, 3)}],
                },
            ],
            table={
                "columns": [
                    {"key": "binRange", "label": "区间"},
                    {"key": "count", "label": "像元数", "numeric": True},
                    {"key": "pct", "label": "频率 (%)", "numeric": True},
                    {"key": "cumPct", "label": "累积 (%)", "numeric": True},
                ],
                "rows": rows,
            },
        )
        return {
            "analysisType": "raster_distribution",
            "band": band,
            "validPixels": valid_count,
            "invalidPixels": invalid_count,
            "min": _round(vmin, 4),
            "max": _round(vmax, 4),
            "mean": _round(mean, 4),
            "std": _round(std, 4),
            "percentiles": {"p5": _round(q05, 4), "p25": _round(q25, 4), "p50": _round(median, 4), "p75": _round(q75, 4), "p95": _round(q95, 4)},
            "analyticsSpec": spec,
        }


def analyze_zonal_statistics(req: Dict[str, Any]) -> Dict[str, Any]:
    zone_field = str(req.get("zoneField") or "zone")
    value_field = str(req.get("valueField") or "value")
    records = req.get("records") or []
    grouped: Dict[str, List[float]] = {}
    zone_oids: Dict[str, List[int]] = {}
    if records:
        for rec in records:
            z = str(rec.get(zone_field) if rec.get(zone_field) is not None else "未分类")
            val = rec.get(value_field)
            if val is None:
                continue
            try:
                fval = float(val)
            except (TypeError, ValueError):
                continue
            if not math.isfinite(fval):
                continue
            grouped.setdefault(z, []).append(fval)
            if "_oid" in rec:
                zone_oids.setdefault(z, []).append(int(rec["_oid"]))
    elif req.get("zoneRaster") and req.get("valueRaster"):
        import rasterio
        with rasterio.open(req["zoneRaster"]) as dz, rasterio.open(req["valueRaster"]) as dv:
            if dz.shape != dv.shape:
                raise ValueError("分区栅格与值栅格行列数不一致，请先重采样并对齐。")
            for _, win in dz.block_windows(1):
                zb = dz.read(1, window=win, masked=True)
                vb = dv.read(1, window=win, masked=True)
                valid = (~np.ma.getmaskarray(zb)) & (~np.ma.getmaskarray(vb))
                if not np.any(valid):
                    continue
                zv = np.asarray(zb.data[valid], dtype=np.int64)
                vv = np.asarray(vb.data[valid], dtype=np.float64)
                vv_ok = np.isfinite(vv)
                zv, vv = zv[vv_ok], vv[vv_ok]
                for uz in np.unique(zv):
                    grouped.setdefault(str(int(uz)), []).extend(vv[zv == uz].tolist())
    else:
        raise ValueError("分区统计需要 records 列表或 zoneRaster + valueRaster。")

    if not grouped:
        raise ValueError("未获取到有效的分区统计数值。")

    stats_rows = []
    box_items = []
    for z, vals in grouped.items():
        arr = np.asarray(vals, dtype=np.float64)
        q1, med, q3 = [float(x) for x in np.percentile(arr, [25, 50, 75])]
        z_oids = zone_oids.get(z, [])[:500]
        where_expr = None
        if records and zone_field != "zone":
            try:
                float(z)
                where_expr = f"{zone_field} = {z}"
            except ValueError:
                where_expr = f"{zone_field} = '{z.replace(chr(39), chr(39)*2)}'"
        row = {
            "zone": z,
            "count": int(len(arr)),
            "sum": _round(arr.sum(), 4),
            "mean": _round(arr.mean(), 4),
            "std": _round(arr.std(), 4),
            "min": _round(arr.min(), 4),
            "median": _round(med, 4),
            "max": _round(arr.max(), 4),
            "_where": where_expr,
            "_oids": z_oids if z_oids else None,
        }
        stats_rows.append(row)
        from analytics_scientific import distribution_item
        item=distribution_item(arr,z,oids=z_oids)
        item["where"]=where_expr
        box_items.append(item)
    stats_rows.sort(key=lambda r: r["mean"], reverse=True)
    top = stats_rows[0]
    bottom = stats_rows[-1]
    zones = [r["zone"] for r in stats_rows]
    # Limit bar/box view readability if too many zones
    chart_rows = stats_rows[:40]
    chart_zones = [r["zone"] for r in chart_rows]
    box_by_name = {b["name"]: b for b in box_items}
    ordered_boxes = [box_by_name[z] for z in chart_zones[:20] if z in box_by_name]
    # Radar compares Top 5 zones across Mean, Max, Sum, Std
    radar_rows = stats_rows[:6]
    max_mean = max(abs(r["mean"]) for r in radar_rows) or 1.0
    max_sum = max(abs(r["sum"]) for r in radar_rows) or 1.0
    max_std = max(abs(r["std"]) for r in radar_rows) or 1.0
    max_hi = max(abs(r["max"]) for r in radar_rows) or 1.0

    spec = _spec(
        title=str(req.get("title") or f"分区统计 ({zone_field} → {value_field})"),
        subtitle=f"共 {len(stats_rows)} 个分区 · 排序指标：均值",
        analysis_type="zonal_statistics",
        layer_name=req.get("layerName"),
        kpis=[
            {"label": "分区数量", "value": len(stats_rows)},
            {"label": "最高均值分区", "value": f"{top['zone']} ({top['mean']})"},
            {"label": "最低均值分区", "value": f"{bottom['zone']} ({bottom['mean']})"},
            {"label": "总和累计", "value": _round(sum(r["sum"] for r in stats_rows), 2)},
        ],
        charts=[
            {
                "id": "zonal_bar",
                "tabLabel": "均值排序柱状图",
                "type": "bar",
                "horizontal": len(chart_zones) > 8,
                "title": f"各分区 {value_field} 均值对比 (点击柱条定位区域)",
                "categories": chart_zones,
                "series": [{"name": "均值", "values": [r["mean"] for r in chart_rows], "whereList": [r["_where"] for r in chart_rows], "oidsList": [r["_oids"] for r in chart_rows]}],
            },
            {
                "id": "zonal_box",
                "tabLabel": "分区箱线分布",
                "type": "scientific_box",
                "title": "各分区内部分布离散特征 (点击箱体定位区域)",
                "items": ordered_boxes,
            },
            {"id":"zonal_violin","tabLabel":"分区小提琴＋箱线图","type":"violin_box","title":"分区分布比较","items":ordered_boxes,"yLabel":value_field},
            {
                "id": "zonal_radar",
                "tabLabel": "多维特征雷达图",
                "type": "radar",
                "title": "Top 分区多指标归一化对比",
                "axes": ["均值", "累计总量", "峰值", "离散度(Std)"],
                "series": [
                    {
                        "name": r["zone"],
                        "values": [
                            _round(abs(r["mean"]) / max_mean, 3),
                            _round(abs(r["sum"]) / max_sum, 3),
                            _round(abs(r["max"]) / max_hi, 3),
                            _round(abs(r["std"]) / max_std, 3),
                        ],
                    }
                    for r in radar_rows
                ],
            },
        ],
        table={
            "columns": [
                {"key": "zone", "label": "分区"},
                {"key": "count", "label": "样本数", "numeric": True},
                {"key": "mean", "label": "均值", "numeric": True},
                {"key": "median", "label": "中位数", "numeric": True},
                {"key": "std", "label": "标准差", "numeric": True},
                {"key": "min", "label": "最小值", "numeric": True},
                {"key": "max", "label": "最大值", "numeric": True},
                {"key": "sum", "label": "总和", "numeric": True},
            ],
            "rows": stats_rows[:300],
        },
    )
    return {"analysisType": "zonal_statistics", "zoneCount": len(stats_rows), "zones": stats_rows[:30], "analyticsSpec": spec}


def analyze_spatial_regression(req: Dict[str, Any]) -> Dict[str, Any]:
    x_name = str(req.get("xField") or "X")
    y_name = str(req.get("yField") or "Y")
    records = req.get("records") or []
    xs, ys, labels, oids = [], [], [], []
    if records:
        for i, rec in enumerate(records):
            xv, yv = rec.get(x_name), rec.get(y_name)
            if xv is None or yv is None:
                continue
            try:
                fx, fy = float(xv), float(yv)
            except (TypeError, ValueError):
                continue
            if math.isfinite(fx) and math.isfinite(fy):
                xs.append(fx)
                ys.append(fy)
                labels.append(str(rec.get(req.get("labelField") or "_oid") or i + 1))
                oids.append(rec.get("_oid"))
    elif req.get("rasterX") and req.get("rasterY"):
        import rasterio
        with rasterio.open(req["rasterX"]) as dx, rasterio.open(req["rasterY"]) as dy:
            if dx.shape != dy.shape:
                raise ValueError("两个栅格行列数不一致，请先对齐后再计算相关性。")
            step = max(1, int(math.sqrt(dx.width * dx.height / 3000.0)))
            ax = dx.read(1, masked=True)[::step, ::step]
            ay = dy.read(1, masked=True)[::step, ::step]
            valid = (~np.ma.getmaskarray(ax)) & (~np.ma.getmaskarray(ay))
            vx = np.asarray(ax.data[valid], dtype=np.float64)
            vy = np.asarray(ay.data[valid], dtype=np.float64)
            ok = np.isfinite(vx) & np.isfinite(vy)
            xs, ys = vx[ok].tolist(), vy[ok].tolist()
            labels = [f"Cell {k}" for k in range(len(xs))]
            oids = [None] * len(xs)
    else:
        raise ValueError("空间相关性回归需要 records 或 rasterX + rasterY。")

    if len(xs) < 3:
        raise ValueError("有效样本点少于 3 个，无法计算回归统计。")

    xa = np.asarray(xs, dtype=np.float64)
    ya = np.asarray(ys, dtype=np.float64)
    if np.std(xa) == 0:
        raise ValueError(f"自变量 {x_name} 方差为 0，无法拟合回归线。")
    slope, intercept = np.polyfit(xa, ya, 1)
    y_hat = slope * xa + intercept
    residuals = ya - y_hat
    ss_res = float(np.sum(residuals ** 2))
    ss_tot = float(np.sum((ya - ya.mean()) ** 2))
    r2 = 1.0 - ss_res / ss_tot if ss_tot > 0 else 0.0
    r = float(np.corrcoef(xa, ya)[0, 1]) if np.std(ya) > 0 else 0.0
    rmse = math.sqrt(ss_res / len(xa))
    n = len(xa)
    t_stat = (r * math.sqrt((n - 2) / max(1e-12, 1.0 - r * r))) if abs(r) < 0.999999 else 999.0
    p_val = _two_tail_p(t_stat)

    pts = [
        {
            "x": _round(float(xa[i]), 4),
            "y": _round(float(ya[i]), 4),
            "label": labels[i],
            "residual": _round(float(residuals[i]), 4),
            "oid": oids[i],
        }
        for i in range(min(len(xa), 1500))
    ]
    rcounts, redges = np.histogram(residuals, bins=16)
    rlabels = [f"{_round(redges[i],2)}~{_round(redges[i+1],2)}" for i in range(len(rcounts))]
    eq = f"y = {_round(slope, 4)}x {'+' if intercept >= 0 else '-'} {_round(abs(intercept), 4)}"
    spec = _spec(
        title=str(req.get("title") or f"相关性与线性回归 ({x_name} vs {y_name})"),
        subtitle=f"样本 N={n} · {eq}",
        analysis_type="spatial_regression",
        layer_name=req.get("layerName"),
        kpis=[
            {"label": "Pearson r", "value": _round(r, 4)},
            {"label": "决定系数 R²", "value": _round(r2, 4)},
            {"label": "回归 RMSE", "value": _round(rmse, 4)},
            {"label": "显著性 p 值", "value": "< 0.001" if p_val < 0.001 else _round(p_val, 4)},
        ],
        charts=[
            {
                "id": "reg_scatter",
                "tabLabel": "回归散点图",
                "type": "scatter",
                "title": f"{eq} (R² = {_round(r2, 4)})",
                "xLabel": x_name,
                "yLabel": y_name,
                "points": pts,
                "line": {"slope": float(slope), "intercept": float(intercept)},
            },
            {
                "id": "reg_residuals",
                "tabLabel": "残差分布直方图",
                "type": "bar",
                "title": "模型残差频数分布",
                "categories": rlabels,
                "series": [{"name": "残差频数", "values": [int(c) for c in rcounts]}],
            },
        ],
        table={
            "columns": [
                {"key": "label", "label": "要素/样本"},
                {"key": "x", "label": x_name, "numeric": True},
                {"key": "y", "label": y_name, "numeric": True},
                {"key": "residual", "label": "残差", "numeric": True},
            ],
            "rows": [{"label": p["label"], "x": p["x"], "y": p["y"], "residual": p["residual"], "_oid": p["oid"]} for p in pts[:250]],
        },
    )
    return {"analysisType": "spatial_regression", "n": n, "r": _round(r, 4), "r2": _round(r2, 4), "slope": _round(slope, 4), "intercept": _round(intercept, 4), "rmse": _round(rmse, 4), "pValue": _round(p_val, 6), "analyticsSpec": spec}


def analyze_category_breakdown(req: Dict[str, Any]) -> Dict[str, Any]:
    cat_field = str(req.get("categoryField") or "category")
    val_field = req.get("valueField")
    records = req.get("records") or []
    agg: Dict[str, Dict[str, Any]] = {}
    cat_oids: Dict[str, List[int]] = {}
    for rec in records:
        c = str(rec.get(cat_field) if rec.get(cat_field) is not None else "未分类")
        if val_field and rec.get(val_field) is not None:
            v = float(rec[val_field])
        elif "_area" in rec:
            v = float(rec["_area"])
        elif "_length" in rec:
            v = float(rec["_length"])
        else:
            v = 1.0
        bucket = agg.setdefault(c, {"value": 0.0, "count": 0})
        bucket["value"] += v
        bucket["count"] += 1
        if "_oid" in rec:
            cat_oids.setdefault(c, []).append(int(rec["_oid"]))
    if not agg:
        raise ValueError("未找到有效分类记录。")
    total = sum(b["value"] for b in agg.values()) or 1.0
    rows = []
    for k, b in agg.items():
        c_oids = cat_oids.get(k, [])[:500]
        try:
            float(k)
            where_expr = f"{cat_field} = {k}"
        except ValueError:
            where_expr = f"{cat_field} = '{k.replace(chr(39), chr(39)*2)}'"
        rows.append({
            "category": k,
            "value": _round(b["value"], 4),
            "count": int(b["count"]),
            "sharePct": _round(b["value"] / total * 100.0, 2),
            "_where": where_expr,
            "_oids": c_oids if c_oids else None,
        })
    rows.sort(key=lambda r: r["value"], reverse=True)
    unit = str(req.get("unit") or ("要素数" if not val_field and "_area" not in records[0] and "_length" not in records[0] else "地图面积/长度单位"))
    spec = _spec(
        title=str(req.get("title") or f"分类结构与占比分析 ({cat_field})"),
        subtitle=f"共 {len(rows)} 个类别 · 总计 {_round(total, 2)} ({unit})",
        analysis_type="category_breakdown",
        layer_name=req.get("layerName"),
        kpis=[
            {"label": "类别数", "value": len(rows)},
            {"label": f"总度量 ({unit})", "value": _round(total, 2)},
            {"label": "第一主导类", "value": f"{rows[0]['category']} ({rows[0]['sharePct']}%)"},
            {"label": "要素总数", "value": sum(r["count"] for r in rows)},
        ],
        charts=[
            {"id": "donut", "tabLabel": "环形占比图", "type": "donut", "title": "各类别结构占比 (点击扇区定位)", "unit": unit, "items": [{"name": r["category"], "value": r["value"], "percent": r["sharePct"], "where": r["_where"], "oids": r["_oids"]} for r in rows[:15]]},
            {"id": "treemap", "tabLabel": "矩形树图 (Treemap)", "type": "treemap", "title": "类别体量矩形树图 (点击矩形定位)", "unit": unit, "items": [{"name": r["category"], "value": r["value"], "percent": r["sharePct"], "where": r["_where"], "oids": r["_oids"]} for r in rows[:25]]},
            {"id": "cat_bar", "tabLabel": "排名柱状图", "type": "bar", "horizontal": True, "title": f"类别排序 ({unit})", "categories": [r["category"] for r in rows[:25]], "series": [{"name": unit, "values": [r["value"] for r in rows[:25]], "whereList": [r["_where"] for r in rows[:25]], "oidsList": [r["_oids"] for r in rows[:25]]}]},
        ],
        table={
            "columns": [
                {"key": "category", "label": "类别"},
                {"key": "count", "label": "要素数", "numeric": True},
                {"key": "value", "label": f"度量 ({unit})", "numeric": True},
                {"key": "sharePct", "label": "占比 (%)", "numeric": True},
            ],
            "rows": rows[:300],
        },
    )
    return {"analysisType": "category_breakdown", "categoryCount": len(rows), "total": _round(total, 4), "topCategories": rows[:10], "analyticsSpec": spec}


def analyze_spatial_autocorrelation(req: Dict[str, Any]) -> Dict[str, Any]:
    val_field = str(req.get("valueField") or "value")
    k_neighbors = min(20, max(2, int(req.get("k") or 8)))
    records = [r for r in (req.get("records") or []) if r.get(val_field) is not None and r.get("_cx") is not None and r.get("_cy") is not None]
    n = len(records)
    if n < 5:
        raise ValueError("空间自相关分析至少需要 5 个带坐标的要素。")
    if n > 2500:
        records = records[:2500]
        n = len(records)
    coords = np.array([[float(r["_cx"]), float(r["_cy"])] for r in records], dtype=np.float64)
    y = np.array([float(r[val_field]) for r in records], dtype=np.float64)
    oids = [r.get("_oid") for r in records]
    y_mean = float(y.mean())
    z = y - y_mean
    m2 = float(np.sum(z ** 2)) / n
    if m2 <= 0:
        raise ValueError(f"属性 {val_field} 方差为 0，无法计算莫兰指数。")
    z_std = z / math.sqrt(m2)

    # Row-standardized k-NN weights matrix W (inverse distance within k nearest neighbors)
    k = min(k_neighbors, n - 1)
    diff = coords[:, None, :] - coords[None, :, :]
    dist = np.sqrt(np.sum(diff ** 2, axis=2))
    np.fill_diagonal(dist, np.inf)
    W = np.zeros((n, n), dtype=np.float64)
    nn_idx = np.argpartition(dist, k, axis=1)[:, :k]
    for i in range(n):
        cols = nn_idx[i]
        d = dist[i, cols]
        w_vals = 1.0 / np.maximum(d, 1e-6)
        W[i, cols] = w_vals / w_vals.sum()

    wz = W @ z_std
    # Since W is row-standardized, S0 = n
    moran_i = float(np.sum(z_std * wz) / n)
    ei = -1.0 / (n - 1)
    S0 = float(n)
    S1 = 0.5 * float(np.sum((W + W.T) ** 2))
    S2 = float(np.sum((W.sum(axis=1) + W.sum(axis=0)) ** 2))
    b2 = float(np.sum(z ** 4) / n) / (m2 ** 2)
    num = n * ((n * n - 3 * n + 3) * S1 - n * S2 + 3 * S0 * S0) - b2 * ((n * n - n) * S1 - 2 * n * S2 + 6 * S0 * S0)
    den = (n - 1) * (n - 2) * (n - 3) * S0 * S0
    var_i = max(1e-12, (num / den) - ei * ei) if den > 0 else 1.0 / n
    z_score = (moran_i - ei) / math.sqrt(var_i)
    p_val = _two_tail_p(z_score)

    # Local Moran I_i = z_std_i * wz_i
    local_i = z_std * wz
    # Approximate analytical local variance under randomization
    wi2 = np.sum(W ** 2, axis=1)
    local_var = np.maximum(1e-9, wi2 * (n - b2) / max(1, n - 1))
    local_z = (local_i - (-wi2 / max(1, n - 1))) / np.sqrt(local_var)

    quad_counts = {"HH (高-高集聚)": 0, "LL (低-低集聚)": 0, "HL (高-低异常)": 0, "LH (低-高异常)": 0, "NS (不显著)": 0}
    pts = []
    rows = []
    for i in range(n):
        sig = abs(float(local_z[i])) >= 1.96
        if z_std[i] >= 0 and wz[i] >= 0:
            q_raw = "HH"
            q_label = "HH (高-高集聚)"
        elif z_std[i] < 0 and wz[i] < 0:
            q_raw = "LL"
            q_label = "LL (低-低集聚)"
        elif z_std[i] >= 0 and wz[i] < 0:
            q_raw = "HL"
            q_label = "HL (高-低异常)"
        else:
            q_raw = "LH"
            q_label = "LH (低-高异常)"
        quad_counts[q_label if sig else "NS (不显著)"] += 1
        pts.append({
            "x": _round(float(z_std[i]), 3),
            "y": _round(float(wz[i]), 3),
            "quad": q_raw,
            "sig": sig,
            "label": f"OID {oids[i]}" if oids[i] is not None else f"要素 {i+1}",
            "oid": oids[i],
        })
        rows.append({
            "label": pts[-1]["label"],
            "value": _round(float(y[i]), 4),
            "z": _round(float(z_std[i]), 3),
            "wz": _round(float(wz[i]), 3),
            "localI": _round(float(local_i[i]), 4),
            "cluster": q_label if sig else f"不显著 ({q_raw}象限)",
            "_oid": oids[i],
        })
    rows.sort(key=lambda r: abs(r["localI"]), reverse=True)
    pattern_label = "显著空间正相关 (集聚)" if moran_i > ei and p_val < 0.05 else "显著空间负相关 (离散)" if moran_i < ei and p_val < 0.05 else "接近随机分布"

    spec = _spec(
        title=str(req.get("title") or f"空间自相关与热点格局 ({val_field})"),
        subtitle=f"k-NN (k={k}) 空间权重 · N={n} · {pattern_label}",
        analysis_type="spatial_autocorrelation",
        layer_name=req.get("layerName"),
        kpis=[
            {"label": "Global Moran's I", "value": _round(moran_i, 4)},
            {"label": "Z 得分", "value": _round(z_score, 3)},
            {"label": "P 值 (显著性)", "value": "< 0.001" if p_val < 0.001 else _round(p_val, 4)},
            {"label": "格局判定", "value": pattern_label},
        ],
        charts=[
            {
                "id": "moran_scatter",
                "tabLabel": "莫兰四象限散点图",
                "type": "scatter",
                "quadrantMode": True,
                "title": f"Moran's I = {_round(moran_i, 4)} (点按象限与显著性着色，点击要素可定位)",
                "xLabel": f"标准化值 z ({val_field})",
                "yLabel": "空间滞后 Wz",
                "points": pts[:1500],
                "line": {"slope": float(moran_i), "intercept": 0.0},
            },
            {
                "id": "lisa_bar",
                "tabLabel": "LISA 集聚分布柱图",
                "type": "bar",
                "title": "局部空间自相关显著类型分布 (p < 0.05)",
                "categories": list(quad_counts.keys()),
                "series": [{"name": "要素数量", "values": list(quad_counts.values())}],
            },
        ],
        table={
            "columns": [
                {"key": "label", "label": "要素"},
                {"key": "value", "label": val_field, "numeric": True},
                {"key": "z", "label": "标准化 Z", "numeric": True},
                {"key": "wz", "label": "空间滞后 Wz", "numeric": True},
                {"key": "localI", "label": "Local Moran Ii", "numeric": True},
                {"key": "cluster", "label": "空间集聚类型"},
            ],
            "rows": rows[:300],
        },
    )
    return {"analysisType": "spatial_autocorrelation", "moranI": _round(moran_i, 4), "zScore": _round(z_score, 4), "pValue": _round(p_val, 6), "pattern": pattern_label, "clusterCounts": quad_counts, "analyticsSpec": spec}


def analyze_landscape_metrics(req: Dict[str, Any]) -> Dict[str, Any]:
    import rasterio
    source = req["source"]
    class_names = {str(k): str(v) for k, v in (req.get("classNames") or {}).items()}
    with rasterio.open(source) as ds:
        if ds.width * ds.height > 25000000:
            raise ValueError("景观指数单次栅格上限为 25,000,000 像元，请裁剪研究区或适当重采样。")
        band = ds.read(1, masked=True)
        valid_mask = ~np.ma.getmaskarray(band)
        total_pixels = int(np.count_nonzero(valid_mask))
        if total_pixels == 0:
            raise ValueError("栅格不含有效像元。")
        data = np.asarray(band.data, dtype=np.int64)
        rx, ry = abs(float(ds.res[0])), abs(float(ds.res[1]))
        if ds.crs and not ds.crs.is_geographic:
            cell_ha = (rx * ry) / 10000.0
            edge_len = 0.5 * (rx + ry)
        else:
            # Approximate metric fallback when geographic
            cell_ha = (rx * 111320.0 * ry * 111320.0) / 10000.0
            edge_len = 0.5 * (rx + ry) * 111320.0
        TA = total_pixels * cell_ha
        unique_vals = np.unique(data[valid_mask])

        # Edge adjacency matrix across landscape
        horiz = valid_mask[:, :-1] & valid_mask[:, 1:]
        vert = valid_mask[:-1, :] & valid_mask[1:, :]
        h_diff = horiz & (data[:, :-1] != data[:, 1:])
        v_diff = vert & (data[:-1, :] != data[1:, :])
        total_like_adj = int(np.count_nonzero(horiz & (data[:, :-1] == data[:, 1:])) + np.count_nonzero(vert & (data[:-1, :] == data[1:, :])))
        total_all_adj = int(np.count_nonzero(horiz) + np.count_nonzero(vert))

        class_rows = []
        total_patches = 0
        max_patch_area = 0.0
        total_edge_all = 0.0
        for val in unique_vals:
            c_name = class_names.get(str(int(val)), str(int(val)))
            mask_c = valid_mask & (data == val)
            px_c = int(np.count_nonzero(mask_c))
            ca = px_c * cell_ha
            pland = ca / TA * 100.0 if TA > 0 else 0.0
            labeled, np_c = _ccl_4_labels(mask_c)
            if np_c > 0:
                sizes = np.bincount(labeled.ravel())[1:]
                largest_ha = float(sizes.max()) * cell_ha
                area_mn = float(sizes.mean()) * cell_ha
            else:
                largest_ha = 0.0
                area_mn = 0.0
            total_patches += np_c
            max_patch_area = max(max_patch_area, largest_ha)
            # Edges for class c: boundary with non-c valid or raster edge/nodata
            edge_px = (
                int(np.count_nonzero((data[:, :-1] == val) & valid_mask[:, :-1] & ((data[:, 1:] != val) | ~valid_mask[:, 1:])))
                + int(np.count_nonzero((data[:, 1:] == val) & valid_mask[:, 1:] & ((data[:, :-1] != val) | ~valid_mask[:, :-1])))
                + int(np.count_nonzero((data[:-1, :] == val) & valid_mask[:-1, :] & ((data[1:, :] != val) | ~valid_mask[1:, :])))
                + int(np.count_nonzero((data[1:, :] == val) & valid_mask[1:, :] & ((data[:-1, :] != val) | ~valid_mask[:-1, :])))
            )
            te = edge_px * edge_len
            total_edge_all += 0.5 * te
            ed = te / TA if TA > 0 else 0.0
            pd = (np_c / TA) * 100.0 if TA > 0 else 0.0  # patches per 100 ha
            lpi = (largest_ha / TA) * 100.0 if TA > 0 else 0.0
            like_c = int(np.count_nonzero(horiz & (data[:, :-1] == val) & (data[:, 1:] == val)) + np.count_nonzero(vert & (data[:-1, :] == val) & (data[1:, :] == val)))
            max_like = max(1, 2 * px_c - 2 * int(math.ceil(math.sqrt(px_c))))
            ai = min(100.0, like_c / float(max_like) * 100.0) if px_c > 1 else 0.0
            class_rows.append({
                "className": c_name, "CA": _round(ca, 2), "PLAND": _round(pland, 2), "NP": int(np_c),
                "PD": _round(pd, 3), "LPI": _round(lpi, 2), "ED": _round(ed, 2), "AREA_MN": _round(area_mn, 2), "AI": _round(ai, 2),
            })

        props = np.array([r["PLAND"] / 100.0 for r in class_rows if r["PLAND"] > 0])
        m_classes = len(props)
        shdi = float(-np.sum(props * np.log(props))) if m_classes > 0 else 0.0
        shei = shdi / math.log(m_classes) if m_classes > 1 else 0.0
        contag = (total_like_adj / float(total_all_adj) * 100.0) if total_all_adj > 0 else 0.0
        l_pd = (total_patches / TA) * 100.0 if TA > 0 else 0.0
        l_lpi = (max_patch_area / TA) * 100.0 if TA > 0 else 0.0
        l_ed = total_edge_all / TA if TA > 0 else 0.0

        class_rows.sort(key=lambda r: r["CA"], reverse=True)
        top_radar = class_rows[:6]
        max_np = max((r["NP"] for r in top_radar), default=1) or 1
        max_ed = max((r["ED"] for r in top_radar), default=1.0) or 1.0
        max_am = max((r["AREA_MN"] for r in top_radar), default=1.0) or 1.0

        spec = _spec(
            title=str(req.get("title") or "景观生态格局指数分析 (Fragstats 级)"),
            subtitle=f"总面积 { _round(TA, 2)} ha · {m_classes} 类 · 总斑块数 {total_patches:,}",
            analysis_type="landscape_metrics",
            layer_name=req.get("layerName"),
            kpis=[
                {"label": "香农多样性 (SHDI)", "value": _round(shdi, 4)},
                {"label": "香农均匀度 (SHEI)", "value": _round(shei, 4)},
                {"label": "斑块密度 (PD /100ha)", "value": _round(l_pd, 2)},
                {"label": "最大斑块指数 (LPI)", "value": f"{_round(l_lpi, 2)}%"},
            ],
            charts=[
                {
                    "id": "landscape_radar",
                    "tabLabel": "地类景观格局雷达图",
                    "type": "radar",
                    "title": "主要地类破碎度与聚合度特征对比",
                    "axes": ["面积占比(PLAND)", "斑块数(NP)", "边缘密度(ED)", "平均斑块(AREA_MN)", "聚合度(AI)"],
                    "series": [
                        {
                            "name": r["className"],
                            "values": [
                                _round(r["PLAND"] / 100.0, 3),
                                _round(r["NP"] / float(max_np), 3),
                                _round(r["ED"] / float(max_ed), 3),
                                _round(r["AREA_MN"] / float(max_am), 3),
                                _round(r["AI"] / 100.0, 3),
                            ],
                        }
                        for r in top_radar
                    ],
                },
                {
                    "id": "landscape_pland",
                    "tabLabel": "面积与斑块数对比",
                    "type": "bar",
                    "title": "各类型面积占比 (PLAND %)",
                    "categories": [r["className"] for r in class_rows],
                    "series": [{"name": "PLAND (%)", "values": [r["PLAND"] for r in class_rows]}],
                },
            ],
            table={
                "columns": [
                    {"key": "className", "label": "地类"},
                    {"key": "CA", "label": "面积(ha)", "numeric": True},
                    {"key": "PLAND", "label": "占比(%)", "numeric": True},
                    {"key": "NP", "label": "斑块数NP", "numeric": True},
                    {"key": "PD", "label": "密度PD", "numeric": True},
                    {"key": "LPI", "label": "LPI(%)", "numeric": True},
                    {"key": "ED", "label": "边缘密度ED", "numeric": True},
                    {"key": "AREA_MN", "label": "均斑面积", "numeric": True},
                    {"key": "AI", "label": "聚合度AI(%)", "numeric": True},
                ],
                "rows": class_rows,
            },
        )
        return {
            "analysisType": "landscape_metrics",
            "landscape": {"TA_ha": _round(TA, 2), "NP": total_patches, "PD": _round(l_pd, 3), "LPI": _round(l_lpi, 2), "ED": _round(l_ed, 2), "SHDI": _round(shdi, 4), "SHEI": _round(shei, 4), "CONTAG": _round(contag, 2)},
            "classes": class_rows,
            "analyticsSpec": spec,
        }


def analyze_terrain_profile(req: Dict[str, Any]) -> Dict[str, Any]:
    import rasterio
    coords = req.get("polyline") or []
    if len(coords) < 2:
        raise ValueError("地形剖面至少需要 2 个折点坐标 [[x1, y1], [x2, y2], ...]。")
    n_samples = min(500, max(10, int(req.get("samples") or 120)))
    dem_path = req["source"]

    # Densify polyline
    pts = np.asarray(coords, dtype=np.float64)
    segs = np.sqrt(np.sum(np.diff(pts, axis=0) ** 2, axis=1))
    cum = np.concatenate([[0.0], np.cumsum(segs)])
    total_len = float(cum[-1])
    if total_len <= 0:
        raise ValueError("剖面线总长度为 0。")
    targets = np.linspace(0.0, total_len, n_samples)
    sx = np.interp(targets, cum, pts[:, 0])
    sy = np.interp(targets, cum, pts[:, 1])

    with rasterio.open(dem_path) as ds:
        sampled = list(ds.sample(zip(sx.tolist(), sy.tolist()), indexes=1, masked=True))
        vals = [None if np.ma.is_masked(s[0]) or not math.isfinite(float(s[0])) else float(s[0]) for s in sampled]
        unit = "m" if (ds.crs and not ds.crs.is_geographic) else "°"
    valid_pairs = [(float(targets[i]), vals[i], float(sx[i]), float(sy[i])) for i in range(len(vals)) if vals[i] is not None]
    if len(valid_pairs) < 2:
        raise ValueError("剖面线与栅格有效范围无足够交集。")

    dists = [p[0] for p in valid_pairs]
    elevs = [p[1] for p in valid_pairs]
    diffs = np.diff(elevs)
    gain = float(np.sum(diffs[diffs > 0]))
    loss = float(np.sum(-diffs[diffs < 0]))
    d_dist = np.maximum(np.diff(dists), 1e-6)
    slopes_pct = [0.0] + [float(diffs[i] / d_dist[i] * 100.0) for i in range(len(diffs))]
    base_elev = float(req["baselineElevation"]) if req.get("baselineElevation") is not None else float(np.mean(elevs))
    cut_fill = [e - base_elev for e in elevs]

    rows = [
        {"dist": _round(valid_pairs[i][0], 2), "x": _round(valid_pairs[i][2], 3), "y": _round(valid_pairs[i][3], 3),
         "elev": _round(elevs[i], 3), "gradePct": _round(slopes_pct[i], 2), "cutFill": _round(cut_fill[i], 3)}
        for i in range(len(valid_pairs))
    ]
    spec = _spec(
        title=str(req.get("title") or "地形纵断面与高程变化分析"),
        subtitle=f"总长 {_round(total_len, 1)} {unit} · 采样点 {len(valid_pairs)} 个 · 基准高程 {_round(base_elev, 2)}",
        analysis_type="terrain_profile",
        kpis=[
            {"label": "最低 / 最高高程", "value": f"{_round(min(elevs), 2)} / {_round(max(elevs), 2)}"},
            {"label": "总高差", "value": _round(max(elevs) - min(elevs), 2)},
            {"label": "累计爬升 (+)", "value": _round(gain, 2)},
            {"label": "累计下降 (-)", "value": _round(loss, 2)},
        ],
        charts=[
            {
                "id": "elev_profile",
                "tabLabel": "高程剖面图",
                "type": "line",
                "area": True,
                "title": "沿线高程起伏断面",
                "xLabel": f"沿线距离 ({unit})",
                "yLabel": "高程",
                "xValues": [r["dist"] for r in rows],
                "series": [{"name": "高程", "values": [r["elev"] for r in rows]}],
            },
            {
                "id": "cut_fill_profile",
                "tabLabel": "挖填方偏离图",
                "type": "bar",
                "title": f"相对基准高程 ({_round(base_elev, 2)}) 的挖填平衡",
                "categories": [str(r["dist"]) for r in rows[::max(1, len(rows) // 30)]],
                "series": [{"name": "挖(+) / 填(-)", "values": [r["cutFill"] for r in rows[::max(1, len(rows) // 30)]]}],
            },
        ],
        table={
            "columns": [
                {"key": "dist", "label": f"距离({unit})", "numeric": True},
                {"key": "elev", "label": "高程", "numeric": True},
                {"key": "gradePct", "label": "坡度(%)", "numeric": True},
                {"key": "cutFill", "label": "高程偏离", "numeric": True},
            ],
            "rows": rows,
        },
    )
    return {"analysisType": "terrain_profile", "length": _round(total_len, 2), "minElevation": _round(min(elevs), 3), "maxElevation": _round(max(elevs), 3), "gain": _round(gain, 2), "loss": _round(loss, 2), "analyticsSpec": spec}


def _mk_uf_curve(x: np.ndarray) -> np.ndarray:
    n = len(x)
    uf = np.zeros(n, dtype=np.float64)
    sk = 0.0
    for k in range(1, n):
        sk += float(np.sum(x[k] > x[:k]))
        ek = k * (k + 1) / 4.0
        vk = k * (k + 1) * (2 * (k + 1) + 5) / 72.0
        uf[k] = (sk - ek) / math.sqrt(vk) if vk > 0 else 0.0
    return uf


def analyze_timeseries_trend(req: Dict[str, Any]) -> Dict[str, Any]:
    periods: List[str] = []
    series_vals: List[float] = []
    box_items: List[Dict[str, Any]] = []
    if req.get("rasters"):
        import rasterio
        labels = req.get("labels") or [f"T{i+1}" for i in range(len(req["rasters"]))]
        for lbl, rpath in zip(labels, req["rasters"]):
            with rasterio.open(rpath) as ds:
                arr = ds.read(1, masked=True).compressed().astype(np.float64)
                arr = arr[np.isfinite(arr)]
                if not len(arr):
                    continue
                periods.append(str(lbl))
                series_vals.append(float(arr.mean()))
                q1, med, q3 = [float(x) for x in np.percentile(arr, [25, 50, 75])]
                box_items.append({"name": str(lbl), "min": _round(arr.min(), 3), "q1": _round(q1, 3), "median": _round(med, 3), "q3": _round(q3, 3), "max": _round(arr.max(), 3)})
    elif req.get("series"):
        for item in req["series"]:
            periods.append(str(item["period"]))
            series_vals.append(float(item["value"]))
    else:
        raise ValueError("时空趋势分析需要 rasters 列表或 series 序列 [{period, value}]。")

    n = len(series_vals)
    if n < 3:
        raise ValueError("时间序列至少需要 3 个期次。")
    y = np.asarray(series_vals, dtype=np.float64)
    # Sen's slope & Mann-Kendall
    slopes = [(y[j] - y[i]) / (j - i) for i in range(n) for j in range(i + 1, n)]
    sen_slope = float(np.median(slopes))
    s_stat = sum(1 if y[j] > y[i] else -1 if y[j] < y[i] else 0 for i in range(n) for j in range(i + 1, n))
    var_s = n * (n - 1) * (2 * n + 5) / 18.0
    z_mk = ((s_stat - 1) / math.sqrt(var_s)) if s_stat > 0 else ((s_stat + 1) / math.sqrt(var_s)) if s_stat < 0 else 0.0
    p_mk = _two_tail_p(z_mk)
    uf = _mk_uf_curve(y)
    ub = -_mk_uf_curve(y[::-1])[::-1]

    crossings = [periods[i] for i in range(1, n) if (uf[i - 1] - ub[i - 1]) * (uf[i] - ub[i]) <= 0]
    trend_text = "显著上升" if z_mk > 1.96 else "显著下降" if z_mk < -1.96 else "略呈上升" if sen_slope > 0 else "略呈下降" if sen_slope < 0 else "平稳无趋势"
    rows = [
        {"period": periods[i], "value": _round(y[i], 4), "uf": _round(uf[i], 3), "ub": _round(ub[i], 3)}
        for i in range(n)
    ]
    charts = [
        {
            "id": "ts_trend",
            "tabLabel": "时序变化趋势图",
            "type": "line",
            "title": f"时间序列均值变化 (Sen's Slope = {_round(sen_slope, 4)}/期)",
            "xLabel": "时期",
            "yLabel": str(req.get("yLabel") or "指标值"),
            "categories": periods,
            "series": [{"name": "实测趋势", "values": [_round(v, 4) for v in y]}],
        },
        {
            "id": "mk_mutation",
            "tabLabel": "Mann-Kendall 突变检验",
            "type": "line",
            "title": "UF / UB 突变检验曲线 (虚线为 ±1.96 置信界)",
            "categories": periods,
            "referenceLines": [1.96, -1.96],
            "series": [
                {"name": "UF", "values": [_round(v, 3) for v in uf]},
                {"name": "UB", "values": [_round(v, 3) for v in ub]},
            ],
        },
    ]
    if box_items:
        charts.append({"id": "ts_box", "tabLabel": "年际箱线离散图", "type": "boxplot", "title": "各期内部空间分布箱线图", "items": box_items})

    spec = _spec(
        title=str(req.get("title") or "时空序列趋势与 Mann-Kendall 突变检验"),
        subtitle=f"共 {n} 期 · 趋势判定：{trend_text}",
        analysis_type="timeseries_trend",
        kpis=[
            {"label": "Sen's 斜率", "value": _round(sen_slope, 4)},
            {"label": "MK 统计量 Z", "value": _round(z_mk, 3)},
            {"label": "显著性 P 值", "value": "< 0.001" if p_mk < 0.001 else _round(p_mk, 4)},
            {"label": "潜在突变点", "value": ", ".join(crossings[:3]) if crossings else "未检测到交叉突变"},
        ],
        charts=charts,
        table={
            "columns": [
                {"key": "period", "label": "期次"},
                {"key": "value", "label": "指标值", "numeric": True},
                {"key": "uf", "label": "MK UF", "numeric": True},
                {"key": "ub", "label": "MK UB", "numeric": True},
            ],
            "rows": rows,
        },
    )
    return {"analysisType": "timeseries_trend", "senSlope": _round(sen_slope, 4), "zMK": _round(z_mk, 4), "pValue": _round(p_mk, 6), "trend": trend_text, "changePoints": crossings, "analyticsSpec": spec}


def analyze_accessibility_lorenz(req: Dict[str, Any]) -> Dict[str, Any]:
    dist_field = str(req.get("distanceField") or "distance")
    pop_field = str(req.get("populationField") or "population")
    supply_field = req.get("supplyField")
    records = req.get("records") or []
    if not records:
        raise ValueError("空间可达性与公平性分析需要 records。")

    dists, pops, supplies = [], [], []
    for rec in records:
        p = float(rec.get(pop_field) or 1.0)
        d = rec.get(dist_field)
        s = rec.get(supply_field) if supply_field else (1.0 / max(1.0, float(d)) if d is not None else 1.0)
        if d is not None:
            dists.append(float(d))
        pops.append(max(0.0, p))
        supplies.append(max(0.0, float(s)))

    # Lorenz & Gini on per-capita service vs population
    pa = np.asarray(pops, dtype=np.float64)
    sa = np.asarray(supplies, dtype=np.float64)
    tot_p = float(pa.sum()) or 1.0
    tot_s = float(sa.sum()) or 1.0
    ratio = sa / np.maximum(pa, 1e-9)
    order = np.argsort(ratio)
    cum_p = np.concatenate([[0.0], np.cumsum(pa[order]) / tot_p * 100.0])
    cum_s = np.concatenate([[0.0], np.cumsum(sa[order]) / tot_s * 100.0])
    area_under = float(np.trapezoid(cum_s / 100.0, cum_p / 100.0) if hasattr(np, "trapezoid") else np.trapz(cum_s / 100.0, cum_p / 100.0))
    gini = max(0.0, min(1.0, 1.0 - 2.0 * area_under))

    charts = [
        {
            "id": "lorenz_curve",
            "tabLabel": "洛伦兹公平性曲线",
            "type": "line",
            "lorenzMode": True,
            "title": f"公共服务空间分配洛伦兹曲线 (Gini = {_round(gini, 4)})",
            "xLabel": "累积人口/要素占比 (%)",
            "yLabel": "累积服务供给占比 (%)",
            "xValues": [_round(v, 2) for v in cum_p[::max(1, len(cum_p) // 60)]],
            "series": [
                {"name": "实际分配曲线", "values": [_round(v, 2) for v in cum_s[::max(1, len(cum_s) // 60)]]},
            ],
        }
    ]
    cov_rows = []
    if dists:
        da = np.asarray(dists, dtype=np.float64)
        max_d = float(da.max())
        thresholds = req.get("thresholds") or [round(max_d * k / 10.0, 1) for k in range(1, 11)]
        cov_pcts = []
        for th in thresholds:
            pct = float(pa[da <= float(th)].sum()) / tot_p * 100.0 if len(pa) == len(da) else float(np.count_nonzero(da <= float(th))) / len(da) * 100.0
            cov_pcts.append(_round(pct, 2))
            cov_rows.append({"threshold": th, "coveragePct": _round(pct, 2)})
        charts.insert(0, {
            "id": "coverage_curve",
            "tabLabel": "累计距离覆盖率曲线",
            "type": "line",
            "area": True,
            "title": "服务圈/距离阈值累计覆盖比例 (%)",
            "xLabel": str(req.get("distanceUnit") or "距离/时间阈值"),
            "yLabel": "累计覆盖率 (%)",
            "categories": [str(t) for t in thresholds],
            "series": [{"name": "累计覆盖 (%)", "values": cov_pcts}],
        })

    spec = _spec(
        title=str(req.get("title") or "空间可达性与分配公平性评估"),
        subtitle=f"样本单元数 {len(records)} · 基尼系数 Gini = {_round(gini, 4)}",
        analysis_type="accessibility_lorenz",
        kpis=[
            {"label": "基尼系数 (Gini)", "value": _round(gini, 4)},
            {"label": "公平度评价", "value": "高度均衡" if gini < 0.2 else "相对合理" if gini < 0.4 else "差距较大"},
            {"label": "统计单元数", "value": len(records)},
            {"label": "覆盖终点阈值", "value": str(cov_rows[-1]["threshold"]) if cov_rows else "—"},
        ],
        charts=charts,
        table={"columns": [{"key": "threshold", "label": "距离/时间阈值", "numeric": True}, {"key": "coveragePct", "label": "累计覆盖率(%)", "numeric": True}], "rows": cov_rows},
    )
    return {"analysisType": "accessibility_lorenz", "gini": _round(gini, 4), "coverage": cov_rows, "analyticsSpec": spec}


def analyze_spectral_accuracy(req: Dict[str, Any]) -> Dict[str, Any]:
    if req.get("matrix") or (req.get("reference") and req.get("predicted")):
        # Confusion Matrix mode
        if req.get("matrix"):
            classes = [str(c) for c in (req.get("classes") or [f"C{i+1}" for i in range(len(req["matrix"]))])]
            cm = np.asarray(req["matrix"], dtype=np.float64)
        else:
            ref = [str(v) for v in req["reference"]]
            pred = [str(v) for v in req["predicted"]]
            classes = sorted(set(ref) | set(pred))
            cidx = {c: i for i, c in enumerate(classes)}
            cm = np.zeros((len(classes), len(classes)), dtype=np.float64)
            for r, p in zip(ref, pred):
                cm[cidx[r], cidx[p]] += 1
        total = float(cm.sum()) or 1.0
        diag = float(np.trace(cm))
        oa = diag / total
        pe = float(np.sum(cm.sum(axis=0) * cm.sum(axis=1))) / (total * total)
        kappa = (oa - pe) / (1.0 - pe) if pe < 1.0 else 1.0
        rows = []
        for i, c in enumerate(classes):
            pa = float(cm[i, i]) / float(cm[i, :].sum()) * 100.0 if cm[i, :].sum() > 0 else 0.0
            ua = float(cm[i, i]) / float(cm[:, i].sum()) * 100.0 if cm[:, i].sum() > 0 else 0.0
            rows.append({"className": c, "pa": _round(pa, 2), "ua": _round(ua, 2), "samples": int(cm[i, :].sum())})
        spec = _spec(
            title=str(req.get("title") or "分类精度评估混淆矩阵"),
            subtitle=f"总体精度 OA = {_round(oa*100, 2)}% · Kappa = {_round(kappa, 4)}",
            analysis_type="spectral_accuracy",
            kpis=[
                {"label": "总体精度 (OA)", "value": f"{_round(oa*100, 2)}%"},
                {"label": "Kappa 系数", "value": _round(kappa, 4)},
                {"label": "验证样本总数", "value": int(total)},
                {"label": "评估类别数", "value": len(classes)},
            ],
            charts=[
                {"id": "cm_heatmap", "tabLabel": "混淆矩阵热力图", "type": "heatmap", "title": "行=真实参照, 列=预测结果", "unit": "样本数", "xLabels": classes, "yLabels": classes, "matrix": [[int(v) for v in row] for row in cm]},
                {"id": "pa_ua_bar", "tabLabel": "PA / UA 精度对比", "type": "bar", "title": "各类别制图精度(PA)与用户精度(UA)", "categories": classes, "series": [{"name": "PA (%)", "values": [r["pa"] for r in rows]}, {"name": "UA (%)", "values": [r["ua"] for r in rows]}]},
            ],
            table={"columns": [{"key": "className", "label": "地类"}, {"key": "samples", "label": "参考样本", "numeric": True}, {"key": "pa", "label": "制图精度 PA(%)", "numeric": True}, {"key": "ua", "label": "用户精度 UA(%)", "numeric": True}], "rows": rows},
        )
        return {"analysisType": "spectral_accuracy", "mode": "confusion_matrix", "overallAccuracy": _round(oa * 100, 2), "kappa": _round(kappa, 4), "analyticsSpec": spec}

    # Spectral correlation & signature mode on multi-band raster
    import rasterio
    source = req["source"]
    with rasterio.open(source) as ds:
        bcount = ds.count
        band_names = req.get("bandNames") or [f"Band {i}" for i in range(1, bcount + 1)]
        step = max(1, int(math.sqrt(ds.width * ds.height / 4000.0)))
        cube = ds.read(masked=True)[:, ::step, ::step]
        valid = ~np.any(np.ma.getmaskarray(cube), axis=0)
        mat = np.asarray(cube.data[:, valid], dtype=np.float64)
        if mat.shape[1] < 2:
            raise ValueError("多波段影像缺乏共同有效像元。")
        corr = np.corrcoef(mat)
        means = mat.mean(axis=1)
        stds = mat.std(axis=1)
        rows = [{"band": band_names[i], "mean": _round(means[i], 3), "std": _round(stds[i], 3)} for i in range(bcount)]
        spec = _spec(
            title=str(req.get("title") or "多波段遥感光谱与相关性分析"),
            subtitle=f"{bcount} 波段 · {ds.width} × {ds.height} 像元",
            analysis_type="spectral_accuracy",
            kpis=[
                {"label": "波段数量", "value": bcount},
                {"label": "最高均值波段", "value": band_names[int(np.argmax(means))]},
                {"label": "最高离散波段", "value": band_names[int(np.argmax(stds))]},
                {"label": "抽样有效像元", "value": int(mat.shape[1])},
            ],
            charts=[
                {"id": "spectral_curve", "tabLabel": "光谱特征均值曲线", "type": "line", "title": "各波段均值分布特征", "categories": band_names, "series": [{"name": "光谱均值", "values": [_round(v, 3) for v in means]}]},
                {"id": "band_corr", "tabLabel": "波段相关性热力图", "type": "heatmap", "title": "波段 Pearson 相关系数矩阵", "unit": "r", "xLabels": band_names, "yLabels": band_names, "matrix": [[_round(float(corr[i, j]), 3) for j in range(bcount)] for i in range(bcount)]},
            ],
            table={"columns": [{"key": "band", "label": "波段"}, {"key": "mean", "label": "均值", "numeric": True}, {"key": "std", "label": "标准差", "numeric": True}], "rows": rows},
        )
        return {"analysisType": "spectral_accuracy", "mode": "spectral", "bands": rows, "analyticsSpec": spec}


def analyze_point_pattern_validation(req: Dict[str, Any]) -> Dict[str, Any]:
    mode = str(req.get("subMode") or "rose")
    records = req.get("records") or []
    if mode == "cv_scatter":
        obs = np.asarray([float(r["observed"]) for r in records], dtype=np.float64)
        pred = np.asarray([float(r["predicted"]) for r in records], dtype=np.float64)
        res = pred - obs
        rmse = float(np.sqrt(np.mean(res ** 2)))
        mae = float(np.mean(np.abs(res)))
        r2 = 1.0 - float(np.sum(res ** 2)) / max(1e-9, float(np.sum((obs - obs.mean()) ** 2)))
        pts = [{"x": _round(obs[i], 3), "y": _round(pred[i], 3), "label": str(records[i].get("label") or i + 1)} for i in range(min(len(obs), 1000))]
        spec = _spec(
            title=str(req.get("title") or "空间插值精度交叉验证 (1:1 诊断)"),
            subtitle=f"样本 {len(obs)} · RMSE = {_round(rmse, 4)} · MAE = {_round(mae, 4)}",
            analysis_type="point_pattern_validation",
            kpis=[{"label": "RMSE", "value": _round(rmse, 4)}, {"label": "MAE", "value": _round(mae, 4)}, {"label": "R²", "value": _round(r2, 4)}, {"label": "平均偏差 MBE", "value": _round(float(res.mean()), 4)}],
            charts=[{"id": "cv_1to1", "tabLabel": "1:1 实测 vs 预测散点", "type": "scatter", "title": "1:1 理想拟合对照图", "xLabel": "实测值", "yLabel": "预测值", "points": pts, "line": {"slope": 1.0, "intercept": 0.0}}],
            table={"columns": [{"key": "label", "label": "点位"}, {"key": "x", "label": "实测", "numeric": True}, {"key": "y", "label": "预测", "numeric": True}], "rows": pts[:200]},
        )
        return {"analysisType": "point_pattern_validation", "subMode": "cv_scatter", "rmse": _round(rmse, 4), "mae": _round(mae, 4), "r2": _round(r2, 4), "analyticsSpec": spec}

    if mode == "ripley_l":
        coords = np.asarray([[float(r["_cx"]), float(r["_cy"])] for r in records if r.get("_cx") is not None], dtype=np.float64)[:1200]
        n = len(coords)
        if n < 5:
            raise ValueError("Ripley's L(d) 至少需要 5 个点。")
        xmin, ymin = coords.min(axis=0)
        xmax, ymax = coords.max(axis=0)
        area = max(1e-6, float((xmax - xmin) * (ymax - ymin)))
        diff = coords[:, None, :] - coords[None, :, :]
        dist = np.sqrt(np.sum(diff ** 2, axis=2))
        max_d = 0.25 * min(xmax - xmin, ymax - ymin) or float(np.median(dist))
        radii = np.linspace(max_d / 12.0, max_d, 12)
        l_obs = []
        for r in radii:
            cnt = float(np.count_nonzero((dist > 0) & (dist <= r)))
            k_val = area * cnt / float(n * (n - 1))
            l_val = math.sqrt(k_val / math.pi) - float(r)
            l_obs.append(_round(l_val, 3))
        # Fast 9-run Monte Carlo envelope
        rng = np.random.default_rng(42)
        sim_l = np.zeros((9, len(radii)))
        for s in range(9):
            pts_s = np.column_stack([rng.uniform(xmin, xmax, n), rng.uniform(ymin, ymax, n)])
            ds = np.sqrt(np.sum((pts_s[:, None, :] - pts_s[None, :, :]) ** 2, axis=2))
            for ri, r in enumerate(radii):
                k_val = area * float(np.count_nonzero((ds > 0) & (ds <= r))) / float(n * (n - 1))
                sim_l[s, ri] = math.sqrt(k_val / math.pi) - float(r)
        hi_env = [_round(v, 3) for v in sim_l.max(axis=0)]
        lo_env = [_round(v, 3) for v in sim_l.min(axis=0)]
        r_labels = [str(_round(r, 1)) for r in radii]
        spec = _spec(
            title=str(req.get("title") or "Ripley's L(d) 多尺度空间点模式包络图"),
            subtitle=f"点数 N={n} · 超过灰带表示显著空间集聚，低于灰带表示均匀排斥",
            analysis_type="point_pattern_validation",
            kpis=[{"label": "点数 N", "value": n}, {"label": "最大分析半径", "value": _round(max_d, 1)}, {"label": "L(d) 峰值", "value": max(l_obs)}, {"label": "显著集聚尺度数", "value": sum(1 for i in range(len(l_obs)) if l_obs[i] > hi_env[i])}],
            charts=[{"id": "ripley_env", "tabLabel": "L(d) 置信包络图", "type": "line", "envelope": {"low": lo_env, "high": hi_env}, "title": "实测 L(d) 曲线 vs 随机分布上下包络线", "categories": r_labels, "series": [{"name": "实测 L(d)", "values": l_obs}]}],
            table={"columns": [{"key": "d", "label": "尺度 d", "numeric": True}, {"key": "l", "label": "实测 L(d)", "numeric": True}, {"key": "hi", "label": "随机上限", "numeric": True}, {"key": "lo", "label": "随机下限", "numeric": True}], "rows": [{"d": _round(radii[i], 2), "l": l_obs[i], "hi": hi_env[i], "lo": lo_env[i]} for i in range(len(radii))]},
        )
        return {"analysisType": "point_pattern_validation", "subMode": "ripley_l", "analyticsSpec": spec}

    # Rose diagram (directional / aspect distribution)
    angles_field = str(req.get("angleField") or "angle")
    dirs = req.get("angles") or [float(r[angles_field]) for r in records if r.get(angles_field) is not None]
    if not dirs:
        raise ValueError("方向玫瑰图需要 angles 数组或 angleField 属性字段。")
    ang = np.mod(np.asarray(dirs, dtype=np.float64), 360.0)
    bins_labels = ["N (0°)", "NNE", "NE (45°)", "ENE", "E (90°)", "ESE", "SE (135°)", "SSE", "S (180°)", "SSW", "SW (225°)", "WSW", "W (270°)", "WNW", "NW (315°)", "NNW"]
    counts = [0] * 16
    for a in ang:
        sector = int(((a + 11.25) % 360.0) // 22.5)
        counts[sector] += 1
    dom_i = int(np.argmax(counts))
    spec = _spec(
        title=str(req.get("title") or "方位 / 方向分布玫瑰图 (Rose Diagram)"),
        subtitle=f"总方向样本 {len(ang)} · 主导方向 {bins_labels[dom_i]}",
        analysis_type="point_pattern_validation",
        kpis=[{"label": "总样本数", "value": len(ang)}, {"label": "主导方位", "value": bins_labels[dom_i]}, {"label": "主方位占比", "value": f"{_round(counts[dom_i]/len(ang)*100, 1)}%"}, {"label": "方位扇区数", "value": 16}],
        charts=[{"id": "rose_polar", "tabLabel": "极坐标玫瑰图", "type": "rose", "title": "16方位频率分布玫瑰图", "categories": bins_labels, "values": counts}],
        table={"columns": [{"key": "dir", "label": "方位"}, {"key": "count", "label": "频数", "numeric": True}, {"key": "pct", "label": "占比(%)", "numeric": True}], "rows": [{"dir": bins_labels[i], "count": counts[i], "pct": _round(counts[i] / len(ang) * 100, 2)} for i in range(16)]},
    )
    return {"analysisType": "point_pattern_validation", "subMode": "rose", "dominantDirection": bins_labels[dom_i], "analyticsSpec": spec}


from analytics_scientific import (analyze_raster_distribution as scientific_raster_distribution,
                                 analyze_correlation, analyze_distribution_compare)

ANALYTICS_HANDLERS = {
    "land_use_matrix": analyze_land_use_matrix,
    "raster_distribution": scientific_raster_distribution,
    "zonal_statistics": analyze_zonal_statistics,
    "spatial_regression": analyze_correlation,
    "correlation_matrix": analyze_correlation,
    "distribution_compare": analyze_distribution_compare,
    "category_breakdown": analyze_category_breakdown,
    "spatial_autocorrelation": analyze_spatial_autocorrelation,
    "landscape_metrics": analyze_landscape_metrics,
    "terrain_profile": analyze_terrain_profile,
    "timeseries_trend": analyze_timeseries_trend,
    "accessibility_lorenz": analyze_accessibility_lorenz,
    "spectral_accuracy": analyze_spectral_accuracy,
    "point_pattern_validation": analyze_point_pattern_validation,
}


def run_analytics(request: Dict[str, Any]) -> Dict[str, Any]:
    if request.get("records") is None and str(request.get("source") or "").lower().endswith((".csv", ".tsv")):
        import csv
        path = str(request["source"])
        with open(path, "r", encoding="utf-8-sig", newline="") as stream:
            records = list(csv.DictReader(stream, delimiter="\t" if path.lower().endswith(".tsv") else ","))
        numeric = []
        for field in (records[0].keys() if records else []):
            present = [row[field] for row in records if row.get(field) not in ("", None)]
            try:
                converted = [float(value) for value in present]
                if converted:
                    numeric.append(field)
                    for row in records:
                        row[field] = float(row[field]) if row.get(field) not in ("", None) else None
            except (ValueError, TypeError):
                pass
        request = dict(request, records=records, availableFields=numeric)
    kind = str(request.get("analysisType") or "").strip().lower()
    handler = ANALYTICS_HANDLERS.get(kind)
    if handler is None:
        raise ValueError(f"不支持的统计分析类型: {kind}。可用类型: {', '.join(sorted(ANALYTICS_HANDLERS))}")
    result = handler(request)
    if request.get("availableFields") and result.get("analyticsSpec"):
        result["analyticsSpec"]["availableFields"] = request["availableFields"]
    return result
