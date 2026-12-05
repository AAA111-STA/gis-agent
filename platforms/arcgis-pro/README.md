# GIS Agent for ArcGIS Pro 3.7

GIS Agent 是 ArcGIS Pro 中的原生可停靠聊天插件。点击功能区顶层 **GIS Agent** 标签打开右侧面板。新建任务时输入区位于中间，发送后固定在底部；可展开每条工具记录查看参数和执行结果。

## 构建与安装

在安装了 ArcGIS Pro 3.7 和 .NET 10 SDK 的 Windows 环境运行。

```powershell
pwsh -File ./build.ps1
```

构建脚本从注册表定位 Pro，也可通过 `-ProDirectory` 指定安装目录。脚本使用宿主安装目录中的公开 SDK 程序集编译，并用宿主 XSD 校验 DAML。输出是 `artifacts/GISAgent.Pro.esriAddinX`。用 ArcGIS Add-In Installation Utility 安装并重新打开 Pro。ESRI 用户目录经过重定向且 ArcGIS Pro 未自动填充程序集缓存时，先关闭 Pro，再运行 `pwsh -File ./install.ps1 -PrepareAssemblyCache`。该安装步骤只为本插件的 GUID 写入程序集。插件需要共用 Pi 运行组件及 Node.js，统一安装包由发布窗口提供。

独立开发时，可在面板 **设置 → 运行组件** 选取共用运行组件的 `index.mjs`，并在需要时选择 Node.js 可执行文件。插件也识别 `GIS_AGENT_RUNTIME`、`GIS_AGENT_NODE`，以及 `%LOCALAPPDATA%\GISAgent\runtime\index.mjs` 和 `%LOCALAPPDATA%\GISAgent\node\node.exe`。节点版本以共用运行组件的包配置为准。

## 使用

1. 打开测试或工作工程及需要分析的地图，在功能区选择 **GIS Agent**。
2. 在设置里填写模型服务地址、模型 ID、API 协议及必要的密钥。选择 **保存设置**。密钥通过 Windows DPAPI 绑定当前用户保存在本机 `%LOCALAPPDATA%\GISAgent\ArcGISPro\settings.json`。
3. 在项目设置里关联科研目录。项目中的地图、图层和地理数据库自动识别。可附加文件、连接文件和移动地理数据库。通过 **+ 数据** 或输入 `@` 引用数据。
4. 发送分析任务。面板展示助手文本、宿主工具参数、结果和错误。可在后台处理工具运行时点击 **停止**。新任务开启新的 Pi 会话。

构建时从本机安装的 ArcPy 包装模块提取系统工具签名、参数与选项，生成供面板查询的工具目录。实际分析使用 ArcGIS Pro 自己的地理处理调度接口，许可和扩展权限沿用当前宿主。项目和数据定义在 Pro 的 MCT 读取。输出可加入活动地图，并在后续步骤使用。工具执行默认关闭 overwriteOutput；具备原位编辑功能的工具仍遵循各自的 ArcGIS 工具语义。

模型服务收到任务描述及相关项目上下文，例如文件路径、图层名称、数据定义与工具输出。发送内容由所选模型端点处理。

## 开发验证

`verification/make_fixture.py` 使用 Pro 自带的 Python 和 ArcPy 构造独立工程、测试栅格和地理数据库。它接收测试目录、空白 APRX 和道路 SHP。开发者在 Pro 中打开生成工程及 **Agent Test** 地图。

`verification/model-fixture.mjs` 提供本地模拟 Chat Completions 服务。传入独立测试目录和端口，将 Pro 面板配置为模型 ID `fixture-pro` 及该端口的 `/v1` 地址。发送任意任务可触发已定义的宿主端到端检查并生成 JSONL 记录。模拟端负责选择工具，ArcGIS Pro 完成真实计算。结果及验证状态以平台交接记录为准。
