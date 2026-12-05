# Monster Hero GIS Agent for ArcMap

面向 ArcMap 10.3–10.8 的原生顶层菜单与纵向聊天停靠面板（按本机 Desktop 版本选择对应构建）。Pi 核心来自项目内固定版本源码，宿主通过 JSONL 子进程协议提供工程、数据和工具回调。

这是独立内嵌的 GIS 智能体：同一 Pi 会话处理自然聊天、问答和工具决策，ArcMap 插件直接调用本地 GIS 能力。发行包包含自身插件与运行组件；旧 MCP 项目仅出现在底层参考写法的许可归属中。

运行 `./build.ps1` 编译 x86 .NET Framework 4.8 插件；默认探测本机已安装的最高 Desktop 版本，并输出到 `out/versions/<version>/GisAgent.ArcMap.esriAddIn`。可用 `-DesktopVersion 10.4` 指定版本，`-ArcMapDir` 覆盖注册表发现的安装目录。对应版本需要在 `Config.xml` 的 Target 与 ArcObjects 引用上保持一致（构建脚本会自动写入 Target 版本）。

`./build.ps1 -NativeSmoke -OutputDirectory out/validation/package` 生成专用原生验证插件。它仅在名为 `ArcMap_Agent_Smoke.mxd` 的自有测试工程内读取同目录 `native-options.json` 并执行验证。验证代码由编译条件排除在正式包之外。最终正式构建必须重新运行不带 `-NativeSmoke` 的命令。

`python build-raster-runtime.py <已下载并固定哈希的归档目录>` 构建独立栅格组件。`python build-delivery.py --base <基础发行目录>` 汇总已构建的插件、Pi 源码、本地 Pi 编译产物、Node 和栅格组件，生成 `out/GISAgent-ArcMap-0.2.0-Windows-x64`。基础目录提供固定 Node 和上游依赖缓存，不会作为运行时路径。Pi 构建方式见项目 `runtime/README.md`。

安装使用发行目录中的 `Install-ArcMap.cmd`；卸载使用 `Uninstall-ArcMap.cmd`。构建产物、实测范围和限制见项目 `handoff/arcmap.md` 及随包《安装说明.md》。

0.2.0 新增 Pi 源码内的扩展管理、DeepSeek/Codex 源码移植、会话恢复、文档读取及原生卡片展示。核对与待验收项见 UI与功能核对.md。

当前UI包含紧凑项目选择/简洁创建/原生选目录三级流程、消息内状态、无角色前缀、单行输入工具、三类模型与模型列表发现、实际权限批准、Windows本地语音输入。安装位置在解析物理路径后的ArcMap Desktop用户目录内GISAgent，避免宿主看不到普通用户目录；当前用户安装记录用于自动定位。最新证据见UI与功能核对.md和handoff/arcmap.md。
