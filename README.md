# Monster Hero GIS Agent for ArcMap

An AI-native GIS assistant embedded in ArcMap. Describe what you need in natural language — find and load layers, run data quality checks, export maps, compute spatial statistics — and every tool call, parameter and result is recorded in the conversation for review.

> This repository hosts **installers and the user guide only**. The application source code is not published. Download from [Releases](../../releases).

## Features

- Conversational GIS: layer discovery and loading, attribute queries, selection statistics, map export
- Data quality checks and raster analysis with charts and summaries
- Auditable execution: every tool call, parameter and output is logged in the chat
- Flexible models: local Ollama (e.g. qwen3) or any OpenAI-compatible endpoint
- Built-in workspace: library, tabs, output artifacts and sources

## Requirements

| Item | Requirement |
| --- | --- |
| OS | Windows 10 1809+ / Windows 11 (x64) |
| GIS | ArcMap 10.8 / 10.8.1 / 10.8.2 |
| Disk | About 1.5 GB installed, plus 2 GB free space |
| Model | Local Ollama, or a cloud/relay OpenAI-compatible endpoint |

No administrator rights required. The product installs per Windows user and never modifies the ArcGIS installation directory.

## Download and install

1. Open [Releases](../../releases) and download the latest `GISAgent-Setup-x.y.z.exe`.
2. Close ArcMap completely, then run the installer and follow the wizard.
3. Start ArcMap and choose **Monster Hero GIS Agent** from the top menu.
4. On first use, configure a model under **Settings → Model** in the panel.

Each release ships a SHA256 checksum for the installer. Upgrading in place keeps your model settings, conversations and project data.

## User guide

- Every release includes the Chinese user guide PDF: installation, model configuration, feature walkthrough and FAQ.

## Uninstall

Any of the following:

1. Windows **Settings → Apps → Installed apps** → **Monster Hero GIS Agent** → Uninstall
2. Start menu → **Monster Hero GIS Agent** → **Uninstall Monster Hero GIS Agent**
3. In the panel: **Settings → Uninstall Monster Hero GIS Agent…**

Uninstalling removes the add-in, runtime and raster dependencies, while keeping model settings and business data.

## Version and feedback

- Current version: **1.0.0**
- Built on DeepSeek Harness (MIT). Third-party notices ship with the installer.
- Questions and suggestions: open an [Issue](../../issues).

---

# 简体中文

ArcMap 内嵌的 GIS 智能体助手。用自然语言完成图层查找、数据质检、制图导出、空间分析等操作，工具调用与结果都显示在对话里，可追溯、可复核。

本仓库用于**发布安装包和用户手册**，不包含程序源码。请前往 [Releases](../../releases) 下载最新版 `GISAgent-Setup-x.y.z.exe`。

- 系统要求：Windows 10 1809+ / Windows 11（x64），ArcMap 10.8 / 10.8.1 / 10.8.2
- 安装无需管理员权限，不影响 ArcGIS 自身安装目录
- 首次使用请在面板左下角 **设置 → 模型** 配置本地 Ollama 或 OpenAI 兼容接口
- 卸载：Windows 应用列表、开始菜单，或插件内 **设置 → 卸载 Monster Hero GIS Agent…**

当前版本 **1.0.0**，基于 DeepSeek Harness（MIT）二次开发。
