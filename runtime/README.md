# Monster Hero Agent 运行组件

产品继续使用原生 ArcMap UI。生产入口为 `node runtime/index.mjs`，启动本项目源码构建的智能体内核；Monster Hero 插件把现有 LF JSONL 接口连接到内核的 Agent、会话、工具、权限和压缩机制。没有用另一套循环模拟 Agent。

源码：`vendor/agent-kernel`，上游为 [DeepSeek Harness](https://github.com/deepseek-ai/deepseek-harness)（第三方 MIT 组件），固定 commit `841f76d3c51966375ebed9b25512ebce4ac02079`，版本 `0.2.3-alpha.3`。完整来源及本地修改记录在 `MONSTER_HERO_SOURCE.json`。该上游版本属于开发预览，本项目验收范围以测试记录为准；产品品牌与运行组件名称均为 Monster Hero。

需要 Node 24.22.3 或兼容的新版本，以及上游声明的 pnpm 11.28.5。在本目录运行 `npm run build`，依次执行本地源码的锁定依赖安装、`build:artifacts`、`build:check`。可执行测试为 `npm test`。发行使用本地源码构建后 `pnpm deploy --prod --legacy` 的闭包；不是执行外部安装的 Agent SDK。

`monster-hero/plugin.mjs`：原生工具循环与 UI 桥接；`provider.mjs`、`native-protocols.mjs`：模型协议翻译；`extensions.mjs`：原生 Skills/MCP 生命周期；`host-tools`：可移植文件、搜索、时间、计算与可恢复删除工具。ArcMap 的实际地理处理仍由宿主原生工具回调执行。

普通聊天不强制读取工程。Agent 自主选择工具；回调结果继续交给同一个智能体会话。发送、文字流、实际工具执行、权限请求、上下文压缩和用量分别投影为现有界面的事件。实时 token 在服务未返回计数时明确标为估算；结束后采用服务报告值。

旧会话正文由原生聊天库保留。首次迁移只把有界历史作为待核实背景交给新会话；旧引擎的内部检查点无法作为新内核原生检查点直接执行。新会话支持真实持久化恢复与分支。

模型密钥只由原生插件设置传入进程内存，不写入 profile、源码包、构建元数据或测试报告。正式安装产物中不包含旧内核源码、依赖或执行入口。

原有图片能力开关和自定义每百万 Token 单价继续生效。明确支持图片的模型可通过原生 `read_image` 读取参考图，五种协议传递真实附件字节；文本模型不假装看图。未知模型能力采取保守的文本模式，可在原有模型设置中明确切换。实时费用只使用用户配置单价和实际/明确标识为估算的 Token，不从中转站模型别名猜价格或账单。
