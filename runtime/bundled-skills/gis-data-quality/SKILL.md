---
name: gis-data-quality
description: 空间数据健康体检、几何拓扑修复与坐标系预处理规范（组合 gis_health_check、gis_repair_geometry、gis_project_raster）。当数据出现投影错位、拓扑报错或分析前质检时使用。
---

# 空间数据质量体检与预处理

1. **全面体检 (`gis_health_check`)**：
   - 检查矢量几何有效性（自相交、空几何、碎面）、属性缺失以及工程内多图层 CRS 是否一致。
2. **安全拓扑修复 (`gis_repair_geometry`)**：
   - 发现几何缺陷时优先调用 `gis_repair_geometry` 原地修复（系统会在修复前自动创建可还原备份快照）。
3. **投影与栅格对齐**：
   - 栅格重投影优先使用高速 `gis_project_raster`；分析面积/距离时必须先将地理坐标系（度）投影到合适的投影坐标系（米，如 CGCS2000 / UTM）。
