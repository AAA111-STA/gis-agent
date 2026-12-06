<p align="center">
  <img src="https://cdn.jsdelivr.net/gh/AAA111-STA/gis-agent@02705c2/docs/assets/readme-banner.png" alt="Monster Hero GIS Agent" width="100%" />
</p>

<h1 align="center">Monster Hero · GIS Agent</h1>

<p align="center">
  <b>English</b> · <a href="README.zh-CN.md">简体中文</a> · <a href="docs/GISAgent-User-Guide-0.11.1-zh.pdf">User guide (PDF, Chinese)</a>
</p>

<p align="center">
  A host-native AI geospatial analyst that turns natural-language goals into real GIS processing, verified results, and map-ready outputs.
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
  <a href="https://github.com/AAA111-STA/gis-agent/releases/tag/v0.11.1"><b>Download installer v0.11.1 (beta, Windows x64)</b></a>
</p>

<p align="center">
  <sub><b>Public beta.</b> Built on <a href="https://github.com/deepseek-ai/deepseek-harness">DeepSeek Harness</a> (MIT); product branding and UI are Monster Hero.</sub>
</p>

---

## What it is

Monster Hero GIS Agent is not a separate GIS application and not a chat window bolted onto a map. It runs **inside the GIS host** as a native add-in, reads the live project, layers, selection and data definitions, then plans and executes real geoprocessing through the host's own geoprocessing engine.

A single request can cover the whole chain: understand the intent, inspect the data, choose tools, run them, verify the output, style it, and add it back to the map.

```text
Natural-language goal
        ↓
Host context: project, layers, CRS, selection, data paths
        ↓
Agent loop: plan → call GIS tools → observe → repair → verify
        ↓
Real geoprocessing: ArcPy / GDAL / host GP scheduler
        ↓
Verified, styled, map-ready output + audit trail
```

### Core principles

- **Native, not external.** The agent works on the open project and the active map, not on an exported copy.
- **Real tools, real data.** It calls ArcPy, GDAL and the host geoprocessing framework; it does not fabricate results.
- **Correctness is verified.** Tool success is not treated as task success. Outputs are checked against expected CRS, extent, values, counts and geometry.
- **Everything is observable.** Every tool call, verification result, token count and cost is recorded and inspectable.

---

## Supported hosts and availability

| Host | Status |
| --- | --- |
| **ArcMap 10.8 / 10.8.1 / 10.8.2** | Public beta. Packaged in the current 0.11.1 Windows x64 installer. |
| **ArcMap 10.3–10.7** | Build architecture and installer selection are ready. No packaged build is included yet; each version needs its own ArcObjects reference assemblies. |
| **QGIS 3.40 LTR** | Source available in `platforms/qgis`, with native dock panel and Processing integration; packaged and validated separately from the main installer. |
| **ArcGIS Pro 3.7** | Source available in `platforms/arcgis-pro`, with native dock pane and Pro geoprocessing integration; built with the Pro SDK and validated separately. |

> Current release scope: **ArcMap 10.8 only**, released as a **public beta**. The repository does not claim that 10.3–10.7 installers are already shipped.

---

## What the agent can do

### 1. Understand and operate the host environment

- Read the current project, active map, layer list, layer data sources, spatial references and selection sets.
- Resolve input paths, output folders and project directories automatically.
- Recognize raster, shapefile, feature class, GeoPackage, File Geodatabase and file-based datasets supported by the host.
- Attach project documents, tables and research files as task context.
- Reference data in a message with `@` and attach files from the panel.
- Add outputs to the active map and continue using them in later steps.
- Work inside a named research project with saved project-to-directory associations.

### 2. Raster analysis

- Reclassification by value, range or table.
- Reprojection and resampling.
- Clip and mask extraction.
- Raster calculator and conditional expressions.
- Slope, aspect and other DEM derivatives.
- Focal statistics and neighborhood analysis.
- Raster to polygon and raster to point.
- Zonal statistics (mean, sum, min, max, etc.).
- Raster statistics, valid-pixel counts and value distributions.
- Batch processing across multiple rasters.
- Automatic spatial analyst license checkout when `_sa` tools are required.

### 3. Vector analysis

- Projection and coordinate transformation.
- Buffer and multiple-ring buffer workflows.
- Clip, intersect, erase, union and merge.
- Spatial join and attribute join.
- Dissolve and aggregation.
- Attribute filtering and query-based selection.
- Feature to point and near analysis.
- Geometry validation, repair and area/length calculation.
- Layer-level data inspection before analysis.

### 4. Data quality, safety and reproducibility

- CRS, extent, cell size and dimension checks.
- Value-domain and forbidden-value checks (for example, confirming old classes disappeared after reclassification).
- Pixel-conservation checks for reclassification and resampling.
- Valid-pixel count, feature count and area checks.
- Geometry health checks (self-intersections, empty geometry, slivers).
- Automatic backup before in-place modification, with restore from the result card.
- Failure rollback instead of leaving half-written outputs.
- Reusable verification cases, including negative cases that must fail.

### 5. Cartography, styling and output

- Add result layers to the current map automatically.
- Apply color ramps and basic layer symbology.
- Generate class-area ranking and composition charts.
- Export figures and processing reports.
- Keep result paths and source references visible in the conversation.
- Use a scientific cartography skill for publication-oriented map presentation.

### 6. Scientific analysis and visualization

The built-in scientific chart workbench derives figures directly from project data:

- Violin + box plots and grouped box plots.
- Grouped means and bar charts.
- Scatter plots with OLS regression line and 95% confidence band.
- Correlation heatmaps.
- Histograms with CDF.
- Class-area ranking and stacked composition charts.
- Exportable publication-style figure specifications (font, size, line width, axis and legend settings).

### 7. Research document and file reading

- Read PDF, DOCX, XLSX and plain-text/code files attached to a task.
- Extract paragraphs and tables from Word documents.
- Read worksheets from Excel workbooks.
- Use document content as task context alongside GIS layers.

### 8. Remote sensing and external data (through MCP)

When a GEE-capable MCP server is enabled, the agent can:

- Search Landsat, Sentinel-2, SRTM, MODIS and other Earth Engine datasets.
- Filter by cloud cover, date and region of interest.
- Build median composites and clip to the current study area.
- Export imagery or DEM tiles into the project directory.
- Verify downloaded rasters and add them to the map with styling.

This capability requires a configured MCP server and the corresponding service credentials; it is not bundled as an offline dataset.

### 9. Automation and extensibility

- Multi-step, multi-tool workflows in a single conversation.
- Batch jobs over directories.
- Built-in skills for data quality, land-use transition, scientific cartography and GEE-to-ArcMap workflows.
- MCP server lifecycle and tool discovery.
- Host tools for files, search, time, arithmetic, web content and recoverable deletion.
- Embedded terminal for scripts and external command-line agents.
- Launch external CLIs such as Codex, Claude Code or Gemini CLI from the terminal workspace (their own accounts and permission models apply).
- Export conversation transcripts and Markdown processing reports.
- Analysis records and replay artifacts for later inspection.

### 10. Agent experience and session management

- Native dock panel with streaming responses and expandable tool records.
- New task, history, rename, pin, archive, delete and move-to-project.
- Conversation branching and restoration.
- Multiple side chats in separate windows.
- Attach and reference data without retyping paths.
- Windows local speech input.
- Outputs and sources panel for everything produced during a task.
- Permission prompts for sensitive operations.
- Adjustable model, context window and pricing settings.

### 11. Model connectivity

- OpenAI-compatible Chat Completions (`openai-completions`).
- OpenAI Responses API (`openai-responses`).
- Ollama native chat protocol (`ollama-chat`).
- User-installed local models for lightweight offline or privacy-sensitive work; complex GIS tasks should use a cloud or relay model.
- No model, endpoint or API key is bundled. Every model service is configured by the user.
- Model discovery and capability detection.
- Image reading only when the selected model explicitly supports vision; text-only models are not pretended to see images.
- API keys stored locally with Windows DPAPI and never written into the repository, build metadata or test reports.

### 12. Observability and cost control

- Input/output tokens reported by the model provider.
- DeepSeek prompt cache hit tokens and cache hit rate.
- Per-conversation ledger and cost estimate using user-configured prices.
- Explicit "estimated" markers when the provider does not return exact usage.
- Tool-call traces, verification outcomes and errors.
- Markdown processing report export.
- Replay records for post-task review.

---

## Not yet available / planned

The following items are intentionally listed as **not shipped** so the capability boundary is clear:

- **Packaged ArcMap 10.3–10.7 builds.** The version-selection architecture is complete, but only the 10.8 build is currently packaged.
- **One unified cross-host installer.** ArcMap has a single-file installer; QGIS and ArcGIS Pro currently have separate source builds and packaging paths.
- **3D / scene analysis** (ArcGlobe, ArcGIS Pro 3D scenes, viewshed in 3D).
- **Network analysis** (routing, service areas, OD cost matrices).
- **Temporal and space-time cube analysis.**
- **LiDAR / point-cloud processing.**
- **Deep-learning image segmentation, object detection and land-cover classification.**
- **Built-in Google Earth Engine access without MCP configuration.**
- **Advanced layout automation and map-book / atlas production.**
- **Cloud sync, multi-user collaboration and team workspaces.**
- **Linux and macOS hosts.**

These are candidates for future releases, not current features.

---

## What makes it different

### 1. Native host integration instead of a separate GIS app

The agent runs inside ArcMap, QGIS or ArcGIS Pro and uses the live project, active map, selection and data definitions. Users do not export data to a separate tool, lose project context, or manually re-import results.

### 2. Verification-first geoprocessing

Most "AI + GIS" demos stop when a tool returns success. This agent treats that as only half the job. It asserts expected CRS, extent, value domain, pixel conservation, valid-pixel counts, feature counts, area and geometry health, then targets repairs at the failing check.

### 3. Durable task state machine

Long tasks have explicit stages, budgets and a no-progress circuit breaker. Failed steps can be rolled back. The agent does not loop forever or silently degrade into repeated no-op retries.

### 4. Scientific-grade analytical output

The chart layer is not a generic dashboard. It produces publication-oriented specifications: violin/box distributions, regression with confidence bands, correlation matrices, histograms with CDF, and exportable figure settings.

### 5. One runtime, multiple GIS hosts

The same agent runtime and JSONL protocol serve ArcMap, QGIS and ArcGIS Pro. Host-specific code stays thin: context, native tools and UI. The agent loop, model adaptation, skills, MCP and session logic are shared.

### 6. Model-agnostic, with optional local inference

Cloud and relay endpoints are the recommended path for main GIS tasks, with OpenAI-compatible and Responses APIs supported. Local Ollama models are optional for lightweight or privacy-sensitive work. Capability detection prevents text-only models from pretending to read images, and sensitive data can stay on the local machine when a local model is used.

### 7. Extensible by design

Skills, MCP servers, host tools and an embedded terminal allow the agent to grow without changing the core loop. External command-line agents can be launched when a task needs capabilities beyond the built-in tools.

### 8. Full observability and audit trail

Token usage, cache hit rate, cost, tool calls, verification results, errors and generated files are all traceable. A task can be reviewed, exported as Markdown, or replayed later.

### 9. Safety around real edits

Before modifying existing data, the agent creates a backup and exposes restore. Verification failures trigger repair or rollback rather than leaving the project in an unknown state.

---

## Architecture

```text
┌─────────────────────────────────────────────────────────────┐
│ GIS host                                                    │
│ ArcMap (C# Add-in / ArcObjects)                             │
│ QGIS (PyQGIS dock panel)                                    │
│ ArcGIS Pro (C# Add-in / Pro SDK)                            │
└───────────────┬─────────────────────────────────────────────┘
                │ JSON over stdio
                │ initialize / prompt / events / permissions
┌───────────────▼─────────────────────────────────────────────┐
│ Monster Hero Agent Runtime (Node 24)                        │
│ agent loop · tool orchestration · skills · MCP · sessions   │
│ context compression · usage accounting · model adapters     │
└───────────────┬─────────────────────────────────────────────┘
                │ request.json / result.json
┌───────────────▼─────────────────────────────────────────────┐
│ GIS execution layer                                         │
│ ArcPy worker (ArcGIS Python)                                │
│ GDAL / Rasterio worker                                      │
│ Host geoprocessing scheduler (ArcGIS Pro / QGIS)            │
└─────────────────────────────────────────────────────────────┘
```

The host owns the project, map and native GIS tools. The runtime owns the agent loop, model protocol, skills, MCP and context management. The execution layer runs real geoprocessing out of process, so long analyses do not block the host UI.

---

## Installation

Installers are published through [Releases](https://github.com/AAA111-STA/gis-agent/releases) and are **not committed to this repository**.

For the current ArcMap 0.11.1 release:

1. Get `GISAgent-Setup-0.11.1.exe` from the [v0.11.1 release page](https://github.com/AAA111-STA/gis-agent/releases/tag/v0.11.1); its SHA256 can be checked against the checksum in the release notes.
2. Close ArcMap completely, including background processes.
3. Run the installer. It checks Windows, ArcMap version, disk space and the matching plugin build.
4. Open ArcMap and choose **Monster Hero GIS Agent** from the top menu.

**Requirements**

- Windows 10 1809 or newer / Windows 11, 64-bit.
- ArcMap 10.8 for the packaged build; 10.3–10.7 require their own builds.
- Microsoft Edge WebView2 Runtime (installed automatically when missing).
- Spatial Analyst license for raster tools that require it.

The installer is per-user and does not require administrator rights.

**Upgrade and uninstall**

To upgrade, run the newer installer on top of the existing installation; model settings, API keys and sessions are kept. To uninstall, use Windows **Settings → Apps → Installed apps**, the **Uninstall Monster Hero GIS Agent** shortcut in the Start menu, or **Settings → Uninstall Monster Hero GIS Agent…** in the plugin panel.

---

## Model configuration

**No model is included.** This project does not bundle a model, an inference service, an endpoint or an API key. You must configure your own cloud/relay service or install your own local model runtime.

The addresses below are illustrative. Configure the endpoint supplied by your own model service; nothing is preconfigured.

### Cloud or relay (recommended for real GIS work)

| Field | Example |
| --- | --- |
| Protocol | `openai-completions` or `openai-responses` |
| Base URL | `https://api.openai.com/v1` or your relay/gateway address |
| Model | Provider model identifier |
| API key | Stored locally with DPAPI |

Use a capable cloud or relay model for multi-step GIS analysis, long context, tool planning and verification loops.

### Local (Ollama, user-installed)

Local models are optional and must be installed and started by the user. Any model already available in your local Ollama instance can be used — the model name must match what `ollama list` reports. A small local model is suitable for simple Q&A, short explanations and lightweight single-step tasks. It is **not recommended as the primary model** for complex geoprocessing, long projects or multi-step verification; use a cloud or relay model for main tasks.

```powershell
ollama list          # show installed models and their exact names/tags
ollama serve         # keep the local service running
ollama pull qwen3:8b # optional: pull a model you actually want to use
```

| Field | Value |
| --- | --- |
| Protocol | `ollama-chat` |
| Base URL | Your local Ollama service; default `http://127.0.0.1:11434` |
| Model | Any name shown by `ollama list` (for example `qwen3:8b`, `llama3.1:8b`, `deepseek-r1:7b`, `gemma3:12b`) |
| Context window | A value the model actually supports and your machine can hold (for example `8192`, `32768`); check with `ollama show <model>` |

Choose the model by capability, not just parameter count:

- Prefer models with tool/function calling and a context window of at least 16k–32k for multi-step GIS work.
- Start with a modest context (8k–32k) to avoid memory exhaustion; raise it only when the model supports it and RAM allows.
- Use `ollama show <model>` to inspect the model's context and parameters, and `ollama ps` to see what is currently loaded.
- Send a simple request first; models with weak tool-use or short context may fail multi-step tasks even if they chat fluently.

> Do not use `openai-completions` against Ollama. It cannot set the real context length, and Ollama may try to allocate the model's default oversized context and fail.

---

## Development

```powershell
# Build the ArcMap add-in for the detected Desktop version
platforms\arcmap\build.ps1

# Build for a specific Desktop version
platforms\arcmap\build.ps1 -DesktopVersion 10.8

# Runtime tests
node --test runtime\*.test.mjs

# GIS analysis sandbox (requires ArcGIS Python 2.7)
& 'C:\Python27\ArcGIS10.8\python.exe' platforms\arcmap\sandbox\sandbox_test.py C:\temp\sandbox
```

The ArcMap build outputs to `out/versions/<version>/GisAgent.ArcMap.esriAddIn`. The installer and delivery scripts select the matching build for the installed Desktop version.

### Repository layout

```text
platforms/arcmap/       ArcMap add-in, ArcPy worker, validators, sandbox and packaging
platforms/qgis/         QGIS plugin source and packaging
platforms/arcgis-pro/   ArcGIS Pro add-in source and verification
runtime/                Agent runtime, Monster Hero adapters, skills and host tools
installer/              Runtime installation and uninstallation scripts
packaging/setup/        Single-file Windows installer
docs/                   User manual and release assets
tests/                  Runtime contract and GIS smoke tests
```

---

## Version 0.11.1

- **Version-matched ArcMap builds.** The build and installer architecture select the plugin build that matches the installed Desktop version; the current package contains the 10.8 build.
- **DeepSeek cache metrics.** Prompt cache hit tokens and cache hit rate are shown in the conversation; input/output tokens use provider-reported usage.
- **Installer robustness.** Fixed Windows PowerShell 5.1 failures when extracting or removing very long `node_modules` paths.
- **Runtime stack.** Node 24.22.3, Monster Hero agent kernel (MIT upstream), isolated ArcPy worker and bundled raster environment.

**2026-12-06 update (same version, installer replaced)**

- **Visible network mode.** Connection errors now state the network mode actually in effect, so a configured but disabled proxy no longer shows up only as a closed connection.
- **Tolerant startup.** The runtime startup deadline is raised from 20s to 90s; a runtime that exits during startup is reported immediately.
- **In-plugin uninstall.** The plugin menu can uninstall the product directly, which is also registered in Windows Apps & features.
- Local models no longer show cache-hit figures; the default context for local models is 32k.

---

## Third-party components

The Monster Hero agent kernel is a secondary development based on the pinned MIT-licensed upstream [`deepseek-ai/deepseek-harness`](https://github.com/deepseek-ai/deepseek-harness) (commit `841f76d3`), referenced as a Git submodule under `runtime/vendor/agent-kernel`. Upstream package identifiers and license are retained for legal attribution; the product name and user-facing branding are Monster Hero. Additional third-party notices are in [THIRD_PARTY_NOTICES.md](platforms/arcmap/THIRD_PARTY_NOTICES.md).
