<p align="center">
  <img src="docs/assets/readme-banner.png" alt="Monster Hero GIS Agent" width="100%" />
</p>

<h1 align="center">Monster Hero · GIS Agent</h1>

<p align="center">
  面向 ArcMap 的 AI 地理分析智能体：用自然语言描述目标，Agent 自主选择工具、执行地理处理、校验结果并加载到地图。
</p>

<p align="center">
  <img src="https://img.shields.io/badge/version-0.11.1-22d3ee" alt="version" />
  <img src="https://img.shields.io/badge/ArcMap-10.8-2b6cb0" alt="ArcMap 10.8" />
  <img src="https://img.shields.io/badge/.NET-Framework%204.8-512bd4" alt=".NET Framework 4.8" />
  <img src="https://img.shields.io/badge/runtime-Node%2024-339933" alt="Node 24" />
  <img src="https://img.shields.io/badge/engine-ArcPy%20%7C%20GDAL-34d399" alt="ArcPy / GDAL" />
</p>

---

## 它是什么

Monster Hero GIS Agent 以原生插件形式嵌入 ArcMap，在聊天面板里接收自然语言任务，自主完成从意图解析到结果上图的全过程：

- **自然语言驱动**：例如“把 7、8 类重分类为 6，并校验像元守恒”，Agent 自动生成工具调用方案。
- **真实地理处理**：通过独立 ArcPy 子进程执行 `Reclassify`、缓冲、裁剪、空间连接、坡度、分区统计等工具，不占用 ArcMap UI 进程。
- **结果语义校验**：执行后自动核对 CRS、尺寸、值域、有效像元数、面积与几何健康度；断言失败会触发定向修复，而不是“成功但结果错误”。
- **任务状态机**：多步骤任务具备阶段、预算与无进展熔断，失败可回滚，避免反复空转。
- **会话可观测**：输入/输出 token、缓存命中率、费用与会话账本均按模型上报的 usage 统计。

## 架构

```text
ArcMap 10.8（C# Add-in / ArcObjects）
        │  JSON over stdio（initialize / prompt / events）
DeepSeek Harness Runtime（Node 24，内置 GIS 工具与任务编排）
        │  request.json / result.json
ArcPy Worker（ArcGIS 10.8 Python 2.7）
        └─ ArcPy / GDAL · dataset_quality 校验
```

插件负责宿主接入、地图与图层上下文、模型设置和结果展示；运行时负责 Agent Loop、工具编排、上下文压缩与用量统计。

## 安装

1. 在仓库 **Releases** 中下载 `GISAgent-ArcMap-0.11.1-Windows-x64.zip`。
2. 完全退出 ArcMap（包括后台进程）。
3. 解压后运行 `Install-ArcMap.cmd`，安装器会校验 SHA256 并安装插件、运行时与栅格运行环境。
4. 重新打开 ArcMap，在工具栏中打开 **Monster Hero** 面板。

**环境要求**：Windows 10/11 x64、ArcMap 10.8；栅格分析需要 Spatial Analyst 许可。

> 安装包较大（约 410 MB），已放在 Releases 附件中，不进入 Git 仓库。

## 模型配置

- **云端**：支持 OpenAI 兼容的 `openai-completions` 与 `openai-responses` 接口。
- **本地**：支持 Ollama 原生协议。推荐 `qwen3:4b`，协议选择 `ollama-chat`，上下文窗口设为 `32768`；不要用 `openai-completions` 访问 Ollama，否则会按模型默认超大上下文加载并导致显存/内存分配失败。

## 已覆盖的分析能力

栅格：重分类（值/区间）、重投影、重采样、裁剪、掩膜提取、栅格计算、坡度、坡向、焦点统计、栅格转面/转点、分区统计。

矢量：投影、缓冲、裁剪、相交、擦除、合并、联合、空间连接、融合、属性筛选、要素转点、近邻分析、几何检查与修复。

校验：CRS/尺寸/范围、值域与禁用值、像元守恒、有效像元数、要素数与面积、几何健康度，并提供反例用例确保断言真的会失败。

## 开发

```powershell
# 构建 ArcMap 插件
platforms\arcmap\build.ps1

# 运行时测试
node --test runtime\*.test.mjs

# GIS 分析沙箱（需 ArcGIS 自带 Python 2.7）
& 'D:\ruanjian\python27\ArcGIS10.8\python.exe' platforms\arcmap\sandbox\sandbox_test.py f:\temp\sandbox
```

当前沙箱共 72 项断言全部通过，包含正向校验与“必须失败”的反例校验。

## 版本 0.11.1

- 指标：接入 DeepSeek 的 `prompt_cache_hit_tokens`，界面显示缓存命中率；输入/输出 token 使用 Harness 上报的 usage。
- 安装器：修复 PowerShell 5.1 在超长 `node_modules` 路径下解包与清理失败的问题。
- 安装包：`GISAgent-ArcMap-0.11.1-Windows-x64.zip`。

## 目录结构

```text
platforms/arcmap/        ArcMap 插件（C#）、ArcPy worker、校验器、沙箱与打包脚本
runtime/                 DeepSeek Harness 运行时与 Monster Hero 插件/模型适配
installer/               安装与运行时部署脚本
docs/                    设计、发布说明与封面资源
```
