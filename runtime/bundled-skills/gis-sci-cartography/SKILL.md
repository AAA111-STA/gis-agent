---
name: gis-sci-cartography
description: SCI 论文研究区图、专题图与期刊插图自动制图规范（组合 gis_style_layer 与 gis_export_layout）。当用户要求制作论文图、研究区图、SCI 插图或高分辨率地图导出时使用。
---

# SCI 论文制图与研究区出图规范

当用户需要生成用于 SCI 期刊或学术论文的地图时，按以下流程自主调用工具完成制图：

1. **检查视图与图层状态**：
   - 先调用 `gis_project_context` 确认当前地图图层、空间参考与显示范围；若图层未居中，先用 `gis_locate_feature` 缩放定位到研究区。
2. **智能符号化配色 (`gis_style_layer`)**：
   - 高程/DEM 优先使用 `terrain` 或 `viridis`（`raster_stretch`）；坡度/强度使用 `ylorrd` 或 `rdylgn`；连续数值分级使用 `graduated`（5–7 级）；分类/行政区划使用 `unique`。
   - 若有多期对比图层，先对第一期图层配色，再用 `referenceLayer` 将符号1:1同步到其余期图层，保证图例与色阶一致。
3. **版面排版与导出 (`gis_export_layout`)**：
   - `dpi` 设为 `300`（位图 PNG）或导出 `.pdf`（矢量/高分辨率排版）；
   - `paperSize` 常规单图用 `A4`（根据研究区长宽比选 `landscape` 或 `portrait`），多要素大图用 `A3`；
   - 设置简洁规范的英文或中英文 `title` 与包含坐标系/数据来源的 `subtitle`；
   - 研究区图保持 `includeGrid: true`（经纬网刻度）、`includeNorthArrow: true`、`includeScaleBar: true`、`includeLegend: true`。
