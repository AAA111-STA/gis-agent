# Third-party notices

Publication charts use Matplotlib 3.11.2 (Matplotlib/PSF license), SciPy 1.18.0
(BSD-3-Clause), NumPy 2.2.6 (BSD), Pillow 13.0.0 (MIT-CMU), svgpath2mpl 0.2.1
(MIT), and pyproj 3.7.2 (MIT). These are bundled in the independent raster/Python
component with their original dist-info license files and pinned versions.
The chart editor, interactive SVG renderer and Matplotlib scene exporter are
implemented in this project. Reference images guide visual styling only;
all densities, quantiles, correlations, counts and geometry derive from input data.

The embedded terminal uses xterm.js 6.0.0 and @xterm/addon-fit 0.11.0 (MIT).
Their original licenses and pinned archive hashes are in terminal-assets/.
The Windows pseudoconsole host is implemented in this project using documented
Windows ConPTY APIs. Microsoft.Web.WebView2 1.0.4370.26 supplies the browser
control and native loader; its SDK license and the signed Microsoft Evergreen
bootstrapper source/hash record are in vendor/webview2/. A machine without the
Evergreen Runtime needs internet access for the bootstrapper dependency install.
The embedded Monster Hero Agent Kernel includes a local source build of
DeepSeek Harness 0.2.3-alpha.3 (MIT), Copyright (c) 2026 DeepSeek, upstream
revision 841f76d3c51966375ebed9b25512ebce4ac02079. Its source archive, original
license, modification record and locally built runtime closure accompany the
release. The upstream package identifiers and license are retained; the
product name and user-facing branding are Monster Hero.
Node.js and the runtime's basic third-party libraries retain their bundled
licenses. The native ArcMap interface is this project's existing interface.

Separately launched terminal tools (Codex, Claude Code, Gemini CLI and the
user's standalone upstream kernel CLI) are installed and authenticated by the user.
Their accounts, licenses and service terms remain separate from this embedded core.

The ArcMap application reference and saved MXD detection follow the ArcObjects
patterns in the local GIS Dual MCP project, which attributes that code to
the [arcmap-mcp project](https://github.com/pedralcg/arcmap-mcp).
The add-in also redistributes Newtonsoft.Json 13.0.4. Both notices follow.

- Copyright (c) 2026 Pedro Alcoba Gómez
- Copyright (c) 2007 James Newton-King

MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

Esri ArcObjects assemblies are supplied by the ArcGIS Desktop installation and
are excluded from this package.

The separate runtime/source archives additionally contain:

- Pi 1.6.0 (MIT), commit faac585884ae2c013a6b1400f3e9e77f10b34bac, including the
  modified GIS core and the Pi MCP/Skill implementations.
- DeepSeek Harness (MIT, Copyright (c) 2026 DeepSeek), commit
  841f76d3c51966375ebed9b25512ebce4ac02079. The full MIT text is reproduced
  below and is also shipped as runtime/vendor/agent-kernel/LICENSE.
- Selected OpenAI Codex source and JavaScript ports (Apache-2.0, Copyright 2025
  OpenAI), commit afe555b9d3e95b4f58b247212565070f1555bc5d. LICENSE and NOTICE
  accompany the actual runtime as well as the source archive.
- npm 11.13.0 (Artistic-2.0); each included dependency retains its own license.
- pypdf 6.17.0 (BSD-3-Clause), with its license in the portable Python component
  and ArcMap source archive.

The source adoption map is runtime/内核组成与源码复用.md. Adapted source headers
identify upstream files and the fixed revisions; these are modified GIS Agent
copies, not releases published by the upstream projects. The ArcMap application
does not depend on a GIS MCP server; optional MCP clients are user-installed
extensions of this independent Agent.
# 天气与地理编码数据

起始页可选天气来自[Open-Meteo](https://open-meteo.com/)，空气质量采用[CAMS](https://open-meteo.com/en/docs/air-quality-api)模型数据，地理编码通过Open-Meteo/GeoNames。展示区域保留来源链接，API响应附时间，空气质量标明US AQI口径。数据许可及公共API使用条件以提供方说明为准；公共免费端点面向非商业使用，本项目未复制或分发其服务端代码。

