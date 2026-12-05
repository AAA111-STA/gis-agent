---
name: gis-landuse-transition
description: 土地利用变化、两期转移矩阵统计与桑基图/弦图可视化流程（组合 gis_health_check、gis_analytics 与 gis_style_layer）。当用户分析两期或多期土地利用/地类变化时使用。
---

# 土地利用转移与变化分析流程

1. **输入对齐与体检 (`gis_health_check`)**：
   - 分析前先检查两期数据的坐标系、像元分辨率或矢量字段是否一致；若坐标系不一致，先执行重投影统一。
2. **转移矩阵与交互图表 (`gis_analytics`)**：
   - 调用 `gis_analytics` 计算两期土地利用转移矩阵（支持输出 Sankey 桑基图与 Chord 弦图），并在统计图表窗口展示。
   - 若需针对特定子区域（如某区县）统计，可先用 `gis_table_query_calc`（`select_stats`）筛选或计算面积变化字段。
3. **多期图件符号统一 (`gis_style_layer`)**：
   - 使用 `referenceLayer` 参数将基准期地类配色同步到目标期图层，确保前后两期地类颜色严格对应，再调用 `gis_export_layout` 导出对比图。
