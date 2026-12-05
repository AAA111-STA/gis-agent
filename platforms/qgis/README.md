# GIS Agent for QGIS

Windows 上以 QGIS 3.40 LTR 为基准。插件使用原生 QGIS 菜单、Qt 停靠面板和 Processing 工具。聊天面板跟随 QGIS 当前界面主题。

## 安装

1. 安装项目的共用运行组件，或在项目根目录运行 npm --prefix runtime run build。源码构建需要 Node.js 22.19 或更高版本。
2. 在 QGIS 选择「插件 → 管理并安装插件 → 从 ZIP 安装」，使用 artifacts/gis_agent_qgis-0.1.1.zip。
3. 从 QGIS 主菜单选择「GIS Agent → 打开聊天面板」。打开「设置」，填模型提供商、模型 ID、服务地址和 API 类型。可以从环境变量加载密钥、在当前会话使用密钥，或用 QGIS 身份验证存储保存。
4. 如已安装共用运行组件，插件会从 %LOCALAPPDATA%\GISAgent 自动查找。也可以在设置中指定 node.exe 与 runtime/index.mjs。

## 使用

- 新任务的标题和输入区居中。输入后选择「发送」或按 Ctrl+Enter。开始对话后输入区固定在底部。
- 从「项目上下文」查看当前 QGIS 工程及图层，或关联科研目录。目录关联随工程保存。用「添加数据」引用文件、GeoPackage 或 FileGDB。
- 模型可搜索 Processing 算法、读取参数、运行分析并查看结果。结果图层默认加入工程。使用新输出路径保存正式成果，可在任务中使用临时结果进行后续步骤。
- 「历史」可打开当前工程在此 QGIS 用户配置下的对话。重开历史后以最近对话恢复上下文。「新任务」开启独立任务。

## 构建与验证

从项目根目录运行以下命令生成 ZIP。

    python platforms/qgis/package.py

validation/run-native.ps1 从独立 profile 启动 QGIS Desktop，尝试在宿主中走 ZIP 安装和完整验证。Windows 打包客户端直接启动异常时，可用 -DesktopShell。validation/run-standalone.ps1 从同一 ZIP 在独立 PyQGIS profile 验证插件入口、窗口布局、底层 Processing、实际模型回调及历史。验收记录见项目 handoff/qgis.md。
