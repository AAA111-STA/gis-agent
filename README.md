# Monster Hero GIS Agent for ArcMap

ArcMap 内嵌的 GIS 智能体助手。用自然语言完成图层查找、数据质检、制图导出、空间分析等操作，工具调用与结果都显示在对话里，可追溯、可复核。

> 本仓库用于**发布安装包和用户手册**，不包含程序源码。下载请前往 [Releases](../../releases)。

## 功能概览

- 对话式 GIS 操作：查找/加载图层、属性查询、选区统计、导出地图
- 数据质检与栅格分析：批量检查、统计汇总、结果图表
- 可复核的执行过程：每一步工具调用、参数与输出都有记录
- 多模型支持：本地 Ollama（如 qwen3）或任意 OpenAI 兼容接口
- 内嵌工作区：资料库、标签页、输出结果与来源管理

## 系统要求

| 项目 | 要求 |
| --- | --- |
| 操作系统 | Windows 10 1809 及以上 / Windows 11（x64） |
| GIS 平台 | ArcMap 10.8 / 10.8.1 / 10.8.2 |
| 磁盘空间 | 安装约需 1.5 GB，另需 2 GB 可用空间 |
| 模型 | 本地 Ollama，或云端/中转站的 OpenAI 兼容接口 |

无需管理员权限，安装到当前 Windows 用户下，不影响 ArcGIS 自身安装目录。

## 下载与安装

1. 打开 [Releases](../../releases) 页面，下载最新版本的 `GISAgent-Setup-x.y.z.exe`。
2. 完全退出 ArcMap，双击安装包，按向导完成安装。
3. 打开 ArcMap，顶部菜单选择 **Monster Hero GIS Agent** 即可使用。
4. 首次使用请在面板左下角 **设置 → 模型** 中配置模型服务。

安装包的 SHA256 校验值随每个版本一起发布，可在下载页核对。

## 用户手册

- 每个 Release 附带中文用户手册 PDF（安装、模型配置、功能使用、常见问题）。
- 覆盖安装会保留模型配置、会话记录和项目数据。

## 卸载

任选一种：

1. Windows **设置 → 应用 → 已安装的应用** → **Monster Hero GIS Agent** → 卸载
2. 开始菜单 → **Monster Hero GIS Agent** → **卸载 Monster Hero GIS Agent**
3. 插件内左下角 **设置 → 卸载 Monster Hero GIS Agent…**

卸载会移除插件、运行组件与栅格依赖，保留模型配置和业务数据。

## 版本与反馈

- 当前版本：**1.0.0**
- 本产品基于 DeepSeek Harness（MIT 许可）二次开发，第三方许可与声明随安装包提供。
- 使用问题或建议请在本仓库提交 [Issue](../../issues)。

---

# Monster Hero GIS Agent for ArcMap (English)

A GIS agent embedded in ArcMap: run layer lookup, data quality checks, cartography exports and spatial analysis in natural language, with every tool call and result recorded for review.

This repository hosts **installers and the user guide only**; source code is not published. Download the latest installer from [Releases](../../releases). Requires ArcMap 10.8.x on Windows 10 1809+ / Windows 11 (x64). Configuration supports local Ollama or any OpenAI-compatible endpoint. This product is built on DeepSeek Harness (MIT).
