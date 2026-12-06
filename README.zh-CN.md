<p align="center">
  <img src="https://cdn.jsdelivr.net/gh/AAA111-STA/gis-agent@02705c2/docs/assets/readme-banner.png" alt="Monster Hero GIS Agent" width="100%" />
</p>

<h1 align="center">Monster Hero · GIS Agent</h1>

<p align="center">
  <a href="README.md">English</a> · <b>简体中文</b> · <a href="docs/GISAgent-User-Guide-0.11.1-zh.pdf">使用手册 PDF（含安装与模型配置）</a>
</p>

<p align="center">
  嵌入 GIS 宿主的 AI 地理分析智能体：把自然语言目标转化为真实地理处理、可验证结果和可直接上图的成果。
</p>

<p align="center">
  <img src="https://img.shields.io/badge/status-Beta-f59e0b" alt="Beta" />
  <img src="https://img.shields.io/badge/version-0.11.1-22d3ee" alt="version" />
  <img src="https://img.shields.io/badge/ArcMap-10.8-2b6cb0" alt="ArcMap 10.8" />
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512bd4" alt=".NET Framework 4.8" />
  <img src="https://img.shields.io/badge/runtime-Node%2024-339933" alt="Node 24" />
  <img src="https://img.shields.io/badge/engine-ArcPy%20%7C%20GDAL-34d399" alt="ArcPy / GDAL" />
</p>

<p align="center">
  <a href="https://github.com/AAA111-STA/gis-agent/releases/tag/v0.11.1"><b>下载安装包 v0.11.1 公测版（Windows x64）</b></a>
</p>

<p align="center">
  <sub><b>公测版（Beta）</b> · 基于 <a href="https://github.com/deepseek-ai/deepseek-harness">DeepSeek Harness</a>（MIT）二次开发，产品品牌与界面为 Monster Hero</sub>
</p>

---

## 它是什么

Monster Hero GIS Agent 不是独立的 GIS 软件，也不是外挂在窗口边的聊天框。它以**原生插件**形式运行在 GIS 宿主内部，直接读取当前工程、图层、选择集和数据定义，再通过宿主自身的地理处理引擎规划并执行真实分析。

一次任务可以覆盖完整链路：理解意图、检查数据、选择工具、执行处理、校验结果、符号化并加载回地图。

```text
自然语言目标
        ↓
宿主上下文：工程、图层、坐标系、选择集、数据路径
        ↓
智能体循环：规划 → 调用 GIS 工具 → 观察结果 → 定向修复 → 校验
        ↓
真实地理处理：ArcPy / GDAL / 宿主 GP 调度
        ↓
经过验证、已符号化、可直接使用的成果 + 全过程审计记录
```

### 核心原则

- **原生嵌入，而非外部工具。** 智能体直接操作打开的工程和活动地图，不需要导出副本再处理。
- **真实工具，真实数据。** 调用 ArcPy、GDAL 和宿主地理处理框架，不编造分析结果。
- **验证正确性，而非只看工具返回。** 工具执行成功不等于任务成功，输出必须通过坐标系、范围、值域、数量和几何校验。
- **全过程可观测。** 每次工具调用、校验结果、Token 用量和费用都可查看、可追溯。

---

## 支持的宿主与可用状态

| 宿主 | 状态 |
| --- | --- |
| **ArcMap 10.8 / 10.8.1 / 10.8.2** | 公测可用（Beta）。已包含在当前 0.11.1 Windows x64 安装包中。 |
| **ArcMap 10.3–10.7** | 构建架构与安装器版本选择已就绪；尚未随包提供构建，需要各版本对应的 ArcObjects 参考程序集。 |
| **QGIS 3.40 LTR** | `platforms/qgis` 提供源码，具备原生停靠面板与 Processing 集成；独立打包与验证，不包含在主安装器中。 |
| **ArcGIS Pro 3.7** | `platforms/arcgis-pro` 提供源码，具备原生停靠面板与 Pro 地理处理集成；使用 Pro SDK 构建并独立验证。 |

> 当前发布范围：**仅 ArcMap 10.8**，以**公测版（Beta）**发布。仓库不会宣称 10.3–10.7 安装包已经交付。

---

## 智能体能做什么

### 1. 理解并操作宿主环境

- 读取当前工程、活动地图、图层列表、数据源、空间参考和选择集。
- 自动解析输入路径、输出目录和工程目录。
- 识别栅格、Shapefile、要素类、GeoPackage、文件地理数据库及宿主支持的常见数据格式。
- 将工程文档、表格和科研资料作为任务上下文附加。
- 在消息中用 `@` 引用数据，或从面板添加附件。
- 把输出加入活动地图，并在后续步骤继续使用。
- 在具名科研项目中保存“项目—目录”关联，按项目组织任务。

### 2. 栅格分析

- 按值、区间或重分类表进行重分类。
- 重投影与重采样。
- 裁剪与掩膜提取。
- 栅格计算器与条件表达式。
- 坡度、坡向及其他 DEM 派生分析。
- 焦点统计与邻域分析。
- 栅格转面、栅格转点。
- 分区统计（均值、总和、最小值、最大值等）。
- 栅格统计、有效像元数与值分布。
- 多栅格批量处理。
- 执行 `_sa` 工具时自动签出 Spatial Analyst 许可。

### 3. 矢量分析

- 投影与坐标转换。
- 缓冲与多环缓冲。
- 裁剪、相交、擦除、联合与合并。
- 空间连接与属性连接。
- 融合与聚合。
- 属性筛选与基于查询的选择。
- 要素转点与近邻分析。
- 几何检查、修复以及面积/长度计算。
- 分析前的图层级数据检查。

### 4. 数据质量、安全与可复现

- 坐标系、范围、像元大小和尺寸校验。
- 值域与禁用值校验（例如确认重分类后旧类别确实消失）。
- 重分类与重采样后的像元守恒校验。
- 有效像元数、要素数与面积校验。
- 几何健康检查（自相交、空几何、碎面）。
- 原地修改前自动备份，可从结果卡片还原。
- 失败回滚，避免留下写了一半的成果。
- 可复用的校验用例，包含“必须失败”的反例，确保断言真的会拦截错误。

### 5. 制图、符号化与输出

- 自动把结果图层加入当前地图。
- 应用色带和基础图层符号化。
- 生成地类面积排名与组成比例图。
- 导出图表和处理报告。
- 在会话中保留结果路径和来源引用。
- 使用科研制图技能输出面向论文/汇报的地图表达。

### 6. 科学分析与可视化

内置科学图表工作台可直接从工程数据生成图表：

- 小提琴图 + 箱线图、分组箱线图。
- 分组均值与柱状图。
- 带 OLS 回归线和 95% 置信带的散点图。
- 相关性热力图。
- 直方图与累计分布（CDF）。
- 地类面积排名与堆叠组成图。
- 可导出的论文风格图表规格（字体、尺寸、线宽、坐标轴与图例设置）。

### 7. 科研文档与文件读取

- 读取任务中附加的 PDF、DOCX、XLSX 和纯文本/代码文件。
- 提取 Word 文档正文段落与表格。
- 读取 Excel 工作表。
- 把文档内容与 GIS 图层一起作为任务上下文。

### 8. 遥感与外部数据（通过 MCP）

启用具备 GEE 能力的 MCP 服务后，可以：

- 检索 Landsat、Sentinel-2、SRTM、MODIS 等 Earth Engine 数据集。
- 按云量、时间和研究区筛选。
- 构建中值合成并按研究区裁剪。
- 把影像或 DEM 导出到项目目录。
- 校验下载的栅格并自动加载、符号化。

该能力依赖已配置的 MCP 服务和相应账号凭据，不是离线内置数据集。

### 9. 自动化与扩展

- 在单个会话中完成多步骤、多工具工作流。
- 对目录执行批量任务。
- 内置数据质量、土地利用转移、科研制图和 GEE 转 ArcMap 等技能。
- MCP 服务生命周期与工具发现。
- 文件、搜索、时间、计算、网页内容和可恢复删除等宿主工具。
- 内置终端，用于脚本和外部命令行智能体。
- 可从终端工作区启动 Codex、Claude Code、Gemini CLI 等外部 CLI（账号与权限由各自管理）。
- 导出会话记录和 Markdown 处理报告。
- 保存分析处理记录与回放材料，便于事后复核。

### 10. 智能体交互与会话管理

- 原生停靠面板，支持流式回复和可展开的工具记录。
- 新建任务、历史记录、重命名、置顶、归档、删除和移入项目。
- 会话分支与恢复。
- 多窗口侧边会话。
- 直接附加和引用数据，无需重复输入路径。
- Windows 本地语音输入。
- “输出内容与来源”面板汇总任务产生的全部文件。
- 敏感操作前弹出权限确认。
- 可配置模型、上下文窗口和价格。

### 11. 模型接入

- OpenAI 兼容 Chat Completions（`openai-completions`）。
- OpenAI Responses API（`openai-responses`）。
- Ollama 原生聊天协议（`ollama-chat`）。
- 用户自行安装的本地模型，适合轻量离线或数据敏感场景；复杂 GIS 任务应使用云端或中转站模型。
- 不内置任何模型、接口地址或 API Key，所有模型服务均由用户自行配置。
- 模型发现与能力探测。
- 仅当所选模型明确支持视觉时才读取图片；文本模型不会假装看图。
- API 密钥使用 Windows DPAPI 绑定当前用户保存在本机，不写入仓库、构建元数据或测试报告。

### 12. 可观测性与成本控制

- 模型服务上报的输入/输出 Token。
- DeepSeek 提示缓存命中 Token 与缓存命中率。
- 按会话记录 Token 账本，并使用用户配置的单价估算费用。
- 服务未返回精确用量时明确标注“估算”。
- 工具调用轨迹、校验结果和错误信息。
- Markdown 处理报告导出。
- 回放记录，便于任务复盘。

---

## 尚未提供 / 规划中

以下能力明确列为**当前未交付**，避免能力边界模糊：

- **ArcMap 10.3–10.7 安装构建。** 版本选择架构已完成，但当前只打包了 10.8 构建。
- **统一跨宿主安装器。** ArcMap 已有单文件安装器；QGIS 与 ArcGIS Pro 目前是独立源码构建与打包流程。
- **三维 / 场景分析**（ArcGlobe、ArcGIS Pro 3D 场景、三维视域）。
- **网络分析**（路径规划、服务区、OD 成本矩阵）。
- **时序与时空立方体分析。**
- **LiDAR / 点云处理。**
- **深度学习影像分割、目标检测与土地覆盖分类。**
- **无需 MCP 配置的内置 Google Earth Engine 访问。**
- **高级版面自动化与地图册 / Atlas 生产。**
- **云同步、多用户协作与团队工作区。**
- **Linux 与 macOS 宿主。**

以上是后续版本候选，不是现有功能。

---

## 我们的不同之处

### 1. 原生宿主集成，而不是独立 GIS 应用

智能体直接运行在 ArcMap、QGIS 或 ArcGIS Pro 内，使用真实工程、活动地图、选择集和数据定义。用户不需要导出数据到另一个工具，也不会丢失工程上下文或手动重新导入结果。

### 2. 验证优先的地理处理

多数“AI + GIS”演示在工具返回成功时就结束了。本智能体只把这一步视为任务的一半：它会校验目标坐标系、范围、值域、像元守恒、有效像元数、要素数、面积和几何健康度，再针对失败的校验定向修复。

### 3. 可持久化的任务状态机

长任务具备明确的阶段、预算和无进展熔断。失败步骤可以回滚，不会无限循环，也不会悄悄退化为反复空转。

### 4. 科研级分析输出

图表层不是通用仪表盘。它输出面向论文的图表规格：小提琴/箱线分布、带置信带的回归、相关矩阵、直方图与 CDF，以及可导出的图表参数。

### 5. 一套运行时，多个 GIS 宿主

同一套智能体运行时和 JSONL 协议服务 ArcMap、QGIS 和 ArcGIS Pro。宿主侧代码保持轻薄，只负责上下文、原生工具和界面；Agent Loop、模型适配、技能、MCP 与会话逻辑全部共享。

### 6. 模型无关，可选本地推理

正式 GIS 任务推荐使用云端或中转站接口，兼容 OpenAI Chat Completions 与 Responses API。本地 Ollama 模型是可选能力，适合轻量或数据敏感场景。能力探测避免文本模型假装读图；使用本地模型时，敏感数据可以完全留在本机。

### 7. 可扩展设计

技能、MCP 服务、宿主工具和内置终端让智能体无需修改核心循环即可扩展。需要超出内置工具的能力时，还可以启动外部命令行智能体。

### 8. 完整可观测与审计轨迹

Token 用量、缓存命中率、费用、工具调用、校验结果、错误和生成文件都可追溯。任务可以复盘、导出为 Markdown，或在之后回放。

### 9. 围绕真实数据修改的安全设计

修改现有数据前自动创建备份并支持还原。校验失败会触发修复或回滚，而不是把工程留在未知状态。

---

## 架构

```text
┌─────────────────────────────────────────────────────────────┐
│ GIS 宿主                                                    │
│ ArcMap（C# Add-in / ArcObjects）                            │
│ QGIS（PyQGIS 停靠面板）                                      │
│ ArcGIS Pro（C# Add-in / Pro SDK）                           │
└───────────────┬─────────────────────────────────────────────┘
                │ JSON over stdio
                │ initialize / prompt / events / permissions
┌───────────────▼─────────────────────────────────────────────┐
│ Monster Hero Agent Runtime（Node 24）                       │
│ Agent Loop · 工具编排 · Skills · MCP · 会话                 │
│ 上下文压缩 · 用量统计 · 模型适配                            │
└───────────────┬─────────────────────────────────────────────┘
                │ request.json / result.json
┌───────────────▼─────────────────────────────────────────────┐
│ GIS 执行层                                                  │
│ ArcPy worker（ArcGIS Python）                               │
│ GDAL / Rasterio worker                                      │
│ 宿主地理处理调度（ArcGIS Pro / QGIS）                        │
└─────────────────────────────────────────────────────────────┘
```

宿主负责工程、地图和原生 GIS 工具；运行时负责 Agent Loop、模型协议、技能、MCP 和上下文管理；执行层在独立进程中运行真实地理处理，长时间分析不会阻塞宿主界面。

---

## 安装

安装包通过 [Releases](https://github.com/AAA111-STA/gis-agent/releases) 分发，**不提交到本仓库**。

当前 ArcMap 0.11.1 版本：

1. 从 [v0.11.1 发布页](https://github.com/AAA111-STA/gis-agent/releases/tag/v0.11.1) 获取 `GISAgent-Setup-0.11.1.exe`；可将其 SHA256 与发布页正文中的校验值核对。
2. 完全退出 ArcMap，包括后台进程。
3. 运行安装器。它会检查 Windows 版本、ArcMap 版本、磁盘空间，并选择匹配的插件构建。
4. 打开 ArcMap，在顶部菜单选择 **Monster Hero GIS Agent**。

**环境要求**

- Windows 10 1809 或更高版本 / Windows 11，64 位。
- 当前安装包对应 ArcMap 10.8；10.3–10.7 需要各自版本的构建。
- Microsoft Edge WebView2 Runtime（缺失时安装器自动安装）。
- 需要 Spatial Analyst 的栅格工具须具备相应许可。

安装器按当前用户安装，不需要管理员权限。

**升级与卸载**

升级时直接运行新版本安装器覆盖安装，模型配置、API 密钥与会话记录会保留。卸载有三种方式：Windows **设置 → 应用 → 已安装的应用**、开始菜单中的 **卸载 Monster Hero GIS Agent**，或插件面板左下角 **设置 → 卸载 Monster Hero GIS Agent…**。

---

## 模型配置

**本项目不内置模型。** 不附带模型、推理服务、接口地址或 API Key。你需要自行配置云端/中转站服务，或自行安装本地模型运行环境。

下文地址均为示例。请填写你自己模型服务提供的接口地址，软件不会预置任何服务。

### 云端或中转站（正式 GIS 任务推荐）

| 字段 | 示例 |
| --- | --- |
| 协议 | `openai-completions` 或 `openai-responses` |
| 接口地址 | `https://api.openai.com/v1` 或你的中转/网关地址 |
| 模型 | 服务商提供的模型标识 |
| API Key | 使用 DPAPI 保存在本机 |

多步骤 GIS 分析、长上下文、工具规划与校验循环，建议使用能力足够的云端或中转站模型。

### 本地模型（Ollama，需用户自行安装）

本地模型是可选能力，必须由用户自行安装并启动。**本机 Ollama 中已有的任意模型都可以使用**，模型名以 `ollama list` 显示的为准。小型本地模型适合简单问答、短说明和轻量单步任务；**不建议作为主模型**承担复杂地理处理、长工程上下文或多步骤校验，正式任务请使用云端或中转站模型。

```powershell
ollama list          # 查看本机已安装的模型与准确名称
ollama serve         # 保持本地服务运行
ollama pull qwen3:8b # 可选：拉取你实际要用的模型
```

| 字段 | 值 |
| --- | --- |
| 协议 | `ollama-chat` |
| 接口地址 | 你本机 Ollama 服务地址，默认 `http://127.0.0.1:11434` |
| 模型 | `ollama list` 中的任意名称，例如 `qwen3:8b`、`llama3.1:8b`、`deepseek-r1:7b`、`gemma3:12b` |
| 上下文窗口 | 按模型实际支持能力与本机内存填写，例如 `8192`、`32768`；可用 `ollama show <模型>` 查看 |

选择模型时优先看能力，而不只是参数量：

- 多步骤 GIS 任务优先选择支持工具调用（function calling）、上下文至少 16k–32k 的模型。
- 先从 8k–32k 的适中上下文开始，避免内存不足；确认模型支持且内存充足后再调大。
- 用 `ollama show <模型>` 查看上下文与参数，用 `ollama ps` 查看当前已加载的模型。
- 先发一句简单任务验证；工具调用能力弱或上下文短的模型即使聊天流畅，也可能无法完成多步任务。

> 不要用 `openai-completions` 访问 Ollama。该接口无法设置真实上下文长度，Ollama 可能按模型默认的超大上下文加载并导致内存分配失败。

---

## 开发

```powershell
# 按本机探测到的 Desktop 版本构建 ArcMap 插件
platforms\arcmap\build.ps1

# 指定 Desktop 版本构建
platforms\arcmap\build.ps1 -DesktopVersion 10.8

# 运行时测试
node --test runtime\*.test.mjs

# GIS 分析沙箱（需要 ArcGIS Python 2.7）
& 'C:\Python27\ArcGIS10.8\python.exe' platforms\arcmap\sandbox\sandbox_test.py C:\temp\sandbox
```

ArcMap 构建输出到 `out/versions/<版本>/GisAgent.ArcMap.esriAddIn`。安装器与交付脚本会按已安装的 Desktop 版本选择对应构建。

### 仓库结构

```text
platforms/arcmap/       ArcMap 插件、ArcPy worker、校验器、沙箱与打包脚本
platforms/qgis/         QGIS 插件源码与打包
platforms/arcgis-pro/   ArcGIS Pro 插件源码与验证
runtime/                智能体运行时、Monster Hero 适配、技能与宿主工具
installer/              运行时安装与卸载脚本
packaging/setup/        单文件 Windows 安装器
docs/                   使用手册与发布资源
tests/                  运行时契约与 GIS 冒烟测试
```

---

## 版本 0.11.1

- **ArcMap 按版本构建。** 构建与安装器会按本机 Desktop 版本选择插件构建；当前包内提供 10.8 构建。
- **DeepSeek 缓存指标。** 对话中显示提示缓存命中 Token 与命中率；输入/输出 Token 使用服务上报的 usage。
- **安装器健壮性。** 修复 Windows PowerShell 5.1 在超长 `node_modules` 路径下解包或清理失败的问题。
- **运行时栈。** Node 24.22.3、Monster Hero 智能体内核（MIT 上游）、独立 ArcPy worker 与内置栅格环境。

**2026-12-06 更新（版本号不变，安装包已替换）**

- **网络方式可见。** 连接类错误注明实际生效的网络方式，代理地址已填但未启用时不再只显示“连接中断”。
- **启动更宽容。** 运行组件启动时限由 20 秒放宽到 90 秒，启动中途退出会立即给出提示。
- **插件内卸载。** 可在插件菜单内直接卸载，并登记到 Windows“应用和功能”。
- 本地模型不显示缓存命中信息，默认上下文为 32k。

---

## 第三方组件

Monster Hero 智能体内核基于固定版本的 MIT 上游 [`deepseek-ai/deepseek-harness`](https://github.com/deepseek-ai/deepseek-harness)（提交 `841f76d3`）二次开发，以 Git 子模块引用并存放于 `runtime/vendor/agent-kernel`。上游包标识与许可证用于法律归属说明；产品名称与用户可见品牌均为 Monster Hero。其他第三方声明见 [THIRD_PARTY_NOTICES.md](platforms/arcmap/THIRD_PARTY_NOTICES.md)。
