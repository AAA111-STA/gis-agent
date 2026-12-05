---
name: gis-gee-to-arcmap
description: 使用 GEE (geeviz) MCP 检索、裁剪并下载遥感影像/DEM/指数数据到当前项目目录，并自动加载至 ArcMap 符号化出图。当用户需要从 Google Earth Engine 获取数据并在 ArcMap 中分析制图时使用。
---

# GEE 数据获取并自动加载至 ArcMap 流程

1. **确认 GEE MCP 状态**：
   - 若尚未看到 `geeviz` 工具，请通过 `tool_search` 检索 `geeviz` / `export_image` / `search_datasets`（若未启用，提示用户在「插件库 → MCP」中启用 `geeviz`）。
2. **获取当前研究区边界**：
   - 调用 `gis_project_context` 或 `gis_inspect_dataset` 读取当前 ArcMap 中研究区图层的经纬度范围（`[west, south, east, north]`），作为 GEE 裁剪范围 `roi`。
3. **检索与导出到项目目录**：
   - 先用 `search_datasets` / `run_code` 筛选影像集合（如 Landsat 8/9、Sentinel-2、SRTM DEM、MODIS NDVI）、按云量过滤并做中值合成与 `clip(roi)`；
   - 使用 `export_image` 或 `geemap.ee_export_image` 将结果直接下载为 `.tif` 文件到**当前项目工作目录**下（避免放到临时目录）。
4. **验证并自动上图配图**：
   - 下载完成后，依次调用 `gis_raster_statistics`（核对有效像元）、`gis_add_to_map`（加载进当前 ArcMap）和 `gis_style_layer`（自动应用合适色带）。
