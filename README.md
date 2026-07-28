# Codex 用量中心

`CodexUsageCenter` 是一款面向 Windows 11 的本机 Codex 用量统计应用。它读取当前用户的 Codex JSONL 会话日志，展示用量事件、Tokens、缓存命中与费用估算；不接入 OpenAI API 账单，也不统计 Claude、Gemini 或其他工具。

> 费用仅根据本地日志与 [models.dev](https://models.dev/) 的模型价格数据估算，不代表 OpenAI 官方账单；用户手动价格始终优先。

## 当前功能

- WinUI 3 原生桌面界面，使用 Thin Desktop Acrylic、卡片级 Acrylic 重模糊、棱镜高光边缘、青紫橙折射环境光，以及与内容连续的透明原生标题栏；保留 Windows 最小化、最大化、关闭按钮和 Snap Layout。
- 默认窗口为 `1280 × 900`，最小窗口为 `640 × 600`；页面包含响应式布局、浅色/深色/跟随系统主题和高对比度资源。
- 四个可用页面：
  - **总览**：KPI、费用概览、趋势图、模型分布、最近调用和最近记录。
  - **请求统计**：按日期、模型和会话筛选的事件列表、详情与分页。
  - **Tokens**：输入、缓存、输出、推理 Tokens 的趋势和模型对比。
  - **设置**：Codex 日志目录、同步状态、模型价格、汇率、主题、玻璃强度和索引重建。
- 启动后在后台扫描日志；文件监视器对新增或变更的 JSONL 文件进行 500 ms 防抖，并每 60 秒执行一次一致性扫描。
- 保存文件字节偏移和累计计数，只解析新增内容；活动会话移动到归档目录后可继承同步游标。
- 使用稳定事件键和数据库唯一约束去重，并处理 fork 会话中重放的父会话用量。
- 不完整的末尾 JSONL 行会留待下次追加后继续解析；单个文件异常会记录为数据健康警告，不影响已导入数据的查询。
- 每次启动只请求一次 models.dev 公开目录，并且只提取、缓存本机统计索引中已经检测到的 OpenAI 模型价格；未使用模型不会写入本地价格表。

## 数据来源

默认 Codex 根目录为 `%USERPROFILE%\.codex`，读取：

```text
%USERPROFILE%\.codex\sessions\YYYY\MM\DD\*.jsonl
%USERPROFILE%\.codex\archived_sessions\*.jsonl
```

导入器识别 `session_meta`、`turn_context` 和 `event_msg/token_count`，支持累计 `total_token_usage` 与单次 `last_token_usage`。日志目录可以在设置页修改。

## 统计口径

所有 Token 计数在 C# 中使用 `ulong`（`System.UInt64`），算术使用 `checked`。推理 Tokens 是输出 Tokens 的子集，不会再次加入总量。

| 指标 | 计算方式 |
| --- | --- |
| 新鲜输入 | `max(输入总量 - 缓存读取 - 缓存写入, 0)` |
| 真实消耗 | `输入总量 + 输出` |
| 缓存命中率 | `缓存读取 / 输入总量`；输入为 0 时显示无数据 |
| 用量事件数（界面显示“请求数”） | 导入并去重、且可关联有效 `session_meta` 的 `event_msg/token_count` 数量 |
| 费用 | `(新鲜输入 × 输入价 + 缓存读取 × 缓存读取价 + 缓存写入 × 缓存写入价 + 输出 × 输出价) / 1,000,000` |
| 节省估算 | `max(全部输入按输入原价计费 - 实际输入费用, 0)` |

这里的“请求数”是本地日志中的可解析用量事件数，不等同于 HTTP/API 请求数、账单请求数、会话数或轮次数；没有产生 `token_count` 的失败、重试或其他调用不会被计入。

累计计数的任一字段回退时，导入器将其视为计数器重置，并以当前值作为新的增量。未知模型没有价格时，费用显示为 `—`，不会按零费用处理。

“节省估算”的基准是把日志记录的 `inputTotal` 全部按该模型的普通输入价计费，再减去新鲜输入、缓存读取和缓存写入分别按用户价格表计算的实际输入侧估算，负值截为零；输出费用不参与这项差额。它只反映当前价格表下的缓存价差，不代表账单优惠、套餐权益、credits 或已经获得的真实节省。

### 精确存储

SQLite `INTEGER` 无法覆盖完整的无符号 64 位范围，因此 Tokens 和请求累计值使用固定 8 字节大端序 `BLOB`，并带有 `CHECK(length(column) = 8)` 约束。导入事务同时维护“小时 × 模型”汇总，查询后在 C# 中使用 `ulong` 聚合，不对 Token BLOB 执行 SQLite `SUM`。

金额、单价和汇率使用 `decimal`。事件表不保存派生费用，修改价格或汇率后会按当前设置重新估算历史数据。

估算与官方账单可能因本地日志缺失或删除、不同 Codex 日志版本的字段语义、模型名称归一化、使用当前价格重估历史、套餐/credits/折扣、税费、账单舍入，以及未写入 `token_count` 的失败或重试调用而不同。因此本应用适合观察本机趋势，不应作为账单对账或付款依据。

## 定价与汇率

- 默认显示货币为 **USD**。
- 每个模型可以分别设置输入、缓存读取、缓存写入和输出的 USD/百万 Tokens 单价。
- 每次程序启动从 `https://models.dev/api.json` 获取一次公开目录，使用 `openai.models[模型 ID].cost`；models.dev 的这些价格字段单位为 USD/百万 Tokens。
- 程序先按提供商前缀、部署后缀和日期后缀规范化模型名，再做精确匹配；只把统计索引中已检测模型的命中结果写入本地价格表和缓存。
- models.dev 未提供 `cache_read` 或 `cache_write` 时，相应缓存价格回退为普通输入价，避免把缓存 Token 误算为免费。
- 手动新增或修改的价格会保存为本地覆盖，后续启动同步不会替换；删除手动值后，可在下一次启动重新采用 models.dev 数据。
- models.dev 请求超时为 8 秒；请求失败时使用最近一次匹配模型缓存。没有缓存或没有匹配价格的模型继续显示 `—`。
- 手动汇率的含义是 `1 USD = X 目标货币`。
- 自动模式读取 [ECB 每日参考汇率](https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml)，通过 EUR 桥接换算 ECB 提供的货币。
- ECB 缓存有效期为 24 小时，请求超时为 8 秒。刷新失败时，如果存在最近缓存，应用继续使用缓存并标记过期状态。
- USD 不需要联网换算；即使汇率模式为自动，显示 USD 时也不会为了费用展示请求 ECB。

## 隐私

- 应用只在本机以只读方式打开 Codex 日志并保存统计元数据，不修改 `.codex` 中的原始文件。
- 数据库不会保存提示词、回复正文或工具输入正文。统计索引会保存事件时间与序号、会话/父会话/rollout 标识、规范化模型与原始模型名、Token 用量、来源文件绝对路径及内部标识、文件长度、字节游标、前缀指纹、同步状态和错误摘要；应用还会保存用户设置、模型价格表与汇率缓存。
- 绝对路径和诊断消息可能包含 Windows 用户名或本机目录结构，因此应用数据目录也应视为私人数据。
- 本地用量不会上传。应用每次启动向 `https://models.dev/api.json` 发送一次 HTTPS GET；该公开接口返回整份目录，因此请求本身不携带本机模型名。启用非 USD 自动汇率时，应用还会向 ECB 每日参考汇率地址发送 HTTPS GET。这些请求使用 `CodexUsageCenter/1.0` User-Agent，不附带 Token、会话、日志内容或本机路径。NuGet 还原、代码签名验证、安装器和操作系统组件自身的联网行为不属于这一应用运行时承诺。
- 应用不需要 OpenAI API Key，也不会调用 OpenAI 账单接口。

打包运行时，应用数据位于当前 MSIX 包的 `LocalState` 目录；无包身份运行时回退到 `%LOCALAPPDATA%\CodexUsageCenter`。主要文件包括：

```text
usage.db
settings.json
model-prices.json
models-dev-prices-cache.json
ecb-rates.json
diagnostics.log
```

## 技术栈

- C# 14、.NET 10
- WinUI 3、Windows App SDK 2.3.1
- CommunityToolkit.Mvvm 8.4.2
- Microsoft.Data.Sqlite 10.0.10、SQLitePCLRaw 2.1.12
- Win2D 1.4.0
- Microsoft.Extensions.Hosting
- xUnit

最低目标系统为 Windows 11 22H2（build 22621）。项目声明 `x64` 和 `ARM64` 目标；两个架构仍应分别完成发布、安装和实机启动验证。

## 许可证

CodexUsageCenter 采用 [MIT License](LICENSE)。

## 开发环境

建议使用：

- Windows 11 22H2 或更高版本
- Visual Studio 2026（18.x），安装 `Microsoft.VisualStudio.Workload.ManagedDesktop`、`Microsoft.VisualStudio.Workload.Universal` 和 `Microsoft.VisualStudio.ComponentGroup.WindowsAppSDK.Cs`
- .NET 10 SDK；`global.json` 固定到已验证的 `10.0.202`，并允许同一特性带内更新补丁
- 启用 Windows Developer Mode，以便 WinApp CLI 注册 `dotnet run` 所需的调试包身份

2026-07-28 对本开发机进行只读核验时，已安装 Visual Studio Professional 2026 `18.5.0`（build `18.5.11709.299`）、MSBuild `18.5.4.18101` 和 .NET SDK `10.0.202`；Visual Studio 安装状态包含 Managed Desktop、Universal、Windows 11 SDK 26100 和 MSBuild 组件。Windows App SDK 本身由项目的 NuGet 引用解析。该记录只是本项目当时使用的已验证基线，不代表其他计算机已具备相同组件。

可以用 Visual Studio 打开 `CodexUsageCenter.slnx`，将平台选择为 `x64`，再启动 `CodexUsageCenter` 项目。

### 命令行构建与运行

在仓库根目录执行：

```powershell
dotnet restore .\CodexUsageCenter\CodexUsageCenter.csproj `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64

dotnet build .\CodexUsageCenter\CodexUsageCenter.csproj `
  -c Debug `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64

dotnet run --project .\CodexUsageCenter\CodexUsageCenter.csproj `
  -c Debug `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64
```

首次还原需要访问 NuGet。项目启用了单项目 MSIX 工具，并通过 WinApp CLI 为 `dotnet run` 提供调试包身份；如果注册失败，请先确认 Windows Developer Mode 已启用，并在 Visual Studio Developer PowerShell 中重试。是否需要提升权限取决于本机策略。

### 测试

```powershell
dotnet test .\CodexUsageCenter.Tests\CodexUsageCenter.Tests.csproj -c Debug
```

测试项目覆盖 Token 算术与重置、`ulong` BLOB 编解码、JSONL 解析、增量导入与去重、SQLite 事务、定价、设置和 ECB 汇率缓存等核心行为。导入集成测试使用临时目录和合成 JSONL，不读取或复制真实提示词内容。此命令不验证 WinUI 启动与视觉效果、辅助功能、MSIX 安装、真实约 10 GB 日志的性能，或 ARM64 实机运行，也不保证兼容尚未纳入样本的未来 Codex 日志格式。

## x64 / ARM64 发布与 MSIX

UI 项目已经声明 `x64`、`ARM64` 两个平台，启用 MSIX tooling，并包含以下自包含发布配置：

```text
CodexUsageCenter/Properties/PublishProfiles/win-x64.pubxml
CodexUsageCenter/Properties/PublishProfiles/win-arm64.pubxml
```

生成各平台的自包含 Release 文件系统发布目录。以下 `dotnet publish` 命令**不会**生成 `.msix` 或 `.msixbundle`，其输出也不应被描述为已安装或已签名的 Windows 包：

```powershell
dotnet publish .\CodexUsageCenter\CodexUsageCenter.csproj `
  -c Release `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64 `
  -p:PublishProfile=win-x64

dotnet publish .\CodexUsageCenter\CodexUsageCenter.csproj `
  -c Release `
  -p:Platform=ARM64 `
  -p:RuntimeIdentifier=win-arm64 `
  -p:PublishProfile=win-arm64
```

要生成可安装的 MSIX，请在 Visual Studio 中使用 **Package and Publish → Create App Packages**，选择旁加载、x64/ARM64（或包含两者的 bundle），并配置发布者与签名证书。证书 Subject 必须与 `Package.appxmanifest` 中的 `Identity Publisher` 完全匹配；当前值为 `CN=CodexUsageCenter`。测试设备需要信任该证书，ARM64 包需要在 ARM64 Windows 设备上验证。

本次交付在 `outputs/` 提供 x64 + ARM64 签名
`CodexUsageCenter-1.0.0-x64-arm64.msixbundle`、对应公钥证书
`CodexUsageCenter-local.cer`，以及免证书安装的 x64 便携包。构建时使用的临时签名私钥已在签名完成后销毁，未随交付保存；安装自签名 MSIX 前仍需由用户明确将公钥证书加入当前用户的“受信任的人”。具体步骤见 [INSTALL.md](INSTALL.md)。ARM64 分支已完成构建、打包和静态结构验证，但仍需 ARM64 Windows 设备完成实际启动验证。

## 目录结构

```text
CodexUsageCenter.slnx
├─ CodexUsageCenter/                 WinUI 3 UI、窗口、页面、图表和 ViewModels
├─ CodexUsageCenter.Domain/          Token、用量、定价、设置等领域模型与精确计算
├─ CodexUsageCenter.Application/     查询、仪表盘编排和服务接口
├─ CodexUsageCenter.Infrastructure/  JSONL 导入、SQLite、价格表、设置和 ECB 汇率
└─ CodexUsageCenter.Tests/           单元与集成测试
```

## 当前边界

- 只统计当前计算机上的 Codex JSONL 日志。
- 费用来自用户价格表，是估算值，不是账单核对工具。
- 不读取 OpenAI API Usage/Billing 数据。
- 不同步多台设备的数据。
- 增量索引按 Codex JSONL 的“追加写入”行为优化；若外部工具原地改写已消费区中段，请在设置页执行“重建索引”。
- 重建索引按文件事务提交；若重建期间断电或被强制终止，重新执行一次“重建索引”即可恢复完整结果。

## 项目许可

CodexUsageCenter 使用根目录中的 [MIT License](LICENSE)。第三方组件仍分别受其自身许可证约束，详见下方第三方声明。

## 实现说明

Codex 父子会话去重只把首条 `session_meta` 作为 rollout 根元数据；父日志必须
完整扫描后再逐条应用 fork 时间截点，因为 JSONL 写入顺序不保证时间戳单调；随后用
`total_token_usage` / `last_token_usage` 签名匹配子日志的回放前缀，只保存前缀
之后的非零 Token 增量。统计算法升级时应用会一次性重建本地索引，避免旧事件
编号与新规则混用。

第三方组件与许可证索引见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
