# Codex 用量中心

**简体中文** · [English](README.md)

CodexUsageCenter 是一款面向 Windows 11 的本机 Codex 用量统计应用。它会增量
索引 Codex JSONL 会话日志，展示 Token、缓存与模型趋势，并根据用户维护的价格表
估算费用。程序不调用 OpenAI 账单接口，也不会把估算结果描述成官方账单。

> 费用由本地日志和当前价格重建。日志缺失、历史价格变化、套餐、credits、折扣、
> 税费及账单侧舍入都可能造成差异。

## 项目解决什么问题

- **本地优先**：用量数据库不复制提示词、回复正文或工具输入正文。
- **增量索引**：为每个文件保存字节游标，避免反复解析庞大的 Codex 历史。
- **精确 Token 计数**：所有 Token 值采用受检的 `ulong` 运算，并用固定八字节
  大端序 SQLite BLOB 覆盖完整 `UInt64` 范围。
- **可编辑费用模型**：每个模型分别保存新鲜输入、缓存读取、缓存写入和输出单价；
  未知价格保持未知，不按零费用处理。
- **默认美元**：非 USD 显示支持手动汇率和带缓存的 ECB 每日参考汇率。
- **可复用 Windows 玻璃组件**：仓库内含可独立构建的
  [`LiquidGlass.WinUI3`](components/LiquidGlass.WinUI3/README.zh-CN.md)，应用的
  所有玻璃表面都由该组件渲染。

## 应用界面

程序提供四个完整页面：

1. **总览**：用量事件 KPI、Token 总量、费用估算、趋势、模型分布、最近调用和
   最近记录。
2. **请求统计**：日期、模型和会话筛选，支持详情与分页。
3. **Tokens**：输入、缓存、输出和推理 Token 趋势及模型对比。
4. **设置**：日志目录、同步状态、价格、汇率、主题、玻璃质量、刷新率策略和
   数据管理。

顶层窗口保留 Windows 原生最小化、最大化和关闭按钮、Snap Layout、键盘操作、
DPI 缩放、浅色/深色/跟随系统主题以及高对比度资源。

## 数据流程

```mermaid
flowchart LR
    A["Codex JSONL 日志"] --> B["增量解析器"]
    B --> C["稳定事件键去重"]
    C --> D["SQLite 事件与小时/模型汇总"]
    D --> E["异步仪表盘查询"]
    F["models.dev 价格目录"] --> G["已检测模型价格缓存"]
    H["ECB 每日汇率"] --> I["24 小时汇率缓存"]
    G --> E
    I --> E
```

默认读取：

```text
%USERPROFILE%\.codex\sessions\YYYY\MM\DD\*.jsonl
%USERPROFILE%\.codex\archived_sessions\*.jsonl
```

导入器识别 `session_meta`、`turn_context` 和
`event_msg/token_count`，兼容累计 `total_token_usage` 与单次
`last_token_usage`。稳定事件键和数据库唯一约束会消除重复扫描、fork 回放以及
活动会话移动到归档目录产生的重复记录。末尾不完整的 JSONL 行会等待后续字节。

只有能够关联有效会话元数据的用量事件才会计数。因此界面中的事件数不等于 HTTP
请求数、账单请求数、会话数或轮次数。

## 统计口径

推理 Token 是输出 Token 的子集，不会重复加入总量。

| 指标 | 定义 |
| --- | --- |
| 新鲜输入 | `max(输入总量 - 缓存读取 - 缓存写入, 0)` |
| 真实消耗 | `输入总量 + 输出` |
| 缓存命中率 | `缓存读取 / 输入总量`；输入为零时无数据 |
| 费用估算 | `(新鲜输入 × 输入价 + 缓存读取 × 缓存读取价 + 缓存写入 × 缓存写入价 + 输出 × 输出价) / 1,000,000` |
| 缓存节省估算 | `max(全部输入按普通输入价计费 - 实际输入侧估算, 0)` |

所有 Token 字段使用 `System.UInt64`。运算置于 `checked` 上下文中，溢出会回滚
当前导入事务而不是静默回绕。SQLite `INTEGER` 无法覆盖完整无符号范围，因此
Token 使用固定长度八字节大端序 BLOB，并带长度约束。金额、单价和汇率使用
`decimal`。

事件记录不固化派生费用；修改价格或汇率后，历史费用会立即按新设置重新估算。

## 定价与汇率

- 默认显示货币为 USD。
- 每次启动只请求一次 [models.dev 目录](https://models.dev/api.json)，并且只为
  本地索引中已经检测到的模型保存匹配价格。
- 手动修改的模型价格优先于自动同步数据。
- models.dev 缺少缓存读取或缓存写入价格时，对应字段回退为普通输入价，不把
  缓存 Token 当作免费。
- 网络超时为八秒；刷新失败但存在缓存时继续使用最近匹配结果。
- 手动汇率含义为 `1 USD = X 目标货币`。
- 非 USD 自动换算读取
  [ECB 每日参考汇率](https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml)，
  通过 EUR 桥接，并缓存 24 小时。
- 显示 USD 时不需要请求 ECB。

models.dev 由社区维护，自动价格及据此计算的费用都不保证与 OpenAI 账单一致。

## LiquidGlass.WinUI3

CodexUsageCenter 使用一个 `LiquidGlassHost` 覆盖整个窗口。卡片、密集数据面板、
筛选器、按钮、Tooltip 和移动导航胶囊分别注册为 `Card`、`Dense` 或 `Pill`
表面。

当前生产渲染器完全位于 DWM 和 Windows Composition 合成链中：

```text
DWM HostBackdrop
  → CompositionBackdropBrush
  → 每个表面的 GaussianBlurEffect
  → 圆角裁剪、染色、边缘高光、内外阴影和交互
  → 普通 XAML 内容
```

该路径不会把 HostBackdrop 或桌面像素读回应用内存，也不声称生产 Composition
后端执行逐像素 HLSL 位移或独立 RGB 通道折射。组件中保留的 HLSL 和 Direct3D 11
代码不会由 `LiquidGlassHost` 自动选择。

在本次验证的 Windows 环境中，普通桌面截图能够保留完整实时窗口，无需截图模式。
这是实测结果，不代表所有 Windows、驱动、远程会话或捕获程序都具有完全相同的
DWM 合成行为。高对比度模式会保留系统颜色；远程桌面环境会报告实时材质不可用，
而不是静默更换渲染契约。

组件公开 API、包结构和生命周期说明见组件
[中文 README](components/LiquidGlass.WinUI3/README.zh-CN.md) 与
[英文 README](components/LiquidGlass.WinUI3/README.md)。

## 隐私边界

- Codex 原始日志以只读方式打开，不会被修改。
- 数据库不保存提示词、回复正文或工具输入正文。
- 持久化元数据包括时间、会话/rollout 标识、模型名、Token、来源文件路径、
  文件游标、指纹、同步状态和精简错误摘要。
- 来源路径和诊断可能暴露 Windows 账户名或目录结构，因此应用数据目录也应视为
  私人数据。
- 运行时联网仅限每次启动一次 models.dev 目录请求，以及可选的 ECB 汇率请求；
  两类请求都不携带日志、Token、会话标识、本机路径或已检测模型名。
- 不需要 OpenAI API Key。

有 MSIX 包身份时，数据位于包的 `LocalState`；无包身份时回退到
`%LOCALAPPDATA%\CodexUsageCenter`。主要文件包括：

```text
usage.db
settings.json
model-prices.json
models-dev-prices-cache.json
ecb-rates.json
diagnostics.log
```

## 系统要求

- Windows 11 22H2（build 22621）或更高版本
- x64 或 ARM64
- 源码构建需要 .NET SDK 10.0.202，以及带 Windows App SDK 工作负载的
  Visual Studio 2026/Build Tools 18.x

应用使用 .NET 10 和 Windows App SDK 2.3.1；独立玻璃组件面向 .NET 8，因此可由
.NET 8–10 的 WinUI 3 应用引用。

## 安装

从 [最新 GitHub Release](https://github.com/JamesLinYJ/CodexUsageCenter/releases/latest)
下载：

- `CodexUsageCenter-1.1.0-win-x64-portable.zip`：解压后直接运行
  `CodexUsageCenter.exe`，无需安装证书。
- `CodexUsageCenter-1.1.0-win-arm64-portable.zip`：ARM64 便携构建。
- `CodexUsageCenter-1.1.0-x64-arm64.msixbundle`：同时包含两种架构的签名包；
  安装前需要信任随附公钥证书。

证书与安装步骤见 [INSTALL.md](INSTALL.md)。请使用 `SHA256SUMS.txt` 校验下载
文件。

## 构建

可以用 Visual Studio 打开 `CodexUsageCenter.slnx`，选择 `x64` 或 `ARM64` 后启动
`CodexUsageCenter` 项目。PowerShell 命令：

```powershell
dotnet restore .\CodexUsageCenter\CodexUsageCenter.csproj `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64

dotnet build .\CodexUsageCenter\CodexUsageCenter.csproj `
  -c Debug `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64 `
  --no-restore

dotnet run --project .\CodexUsageCenter\CodexUsageCenter.csproj `
  -c Debug `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64
```

首次还原需要访问 NuGet。`dotnet run` 可能需要启用 Windows Developer Mode 才能
注册调试包身份。

## 测试与验证

```powershell
dotnet test .\CodexUsageCenter.Tests\CodexUsageCenter.Tests.csproj `
  -c Debug

dotnet test `
  .\components\LiquidGlass.WinUI3\tests\LiquidGlass.WinUI3.Tests\LiquidGlass.WinUI3.Tests.csproj `
  -c Debug `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64
```

v1.1.0 源码已经完成：

- 应用、领域和基础设施测试 93/93 通过；
- 组件与着色器契约测试 55/55 通过；
- x64 Debug 与 ARM64 Release 构建均为零警告、零错误；
- x64 真实窗口保持响应，Composition 渲染器状态为 Active，并通过普通桌面截图
  验证。

ARM64 已在 x64 Windows 上完成构建和包结构检查，但尚未在真实 ARM64 Windows
设备上启动。自动测试使用合成 JSONL，不证明所有未来 Codex 日志格式都兼容，也不
等同于对任意多 GB 历史的性能保证。

## 仓库结构

```text
CodexUsageCenter.slnx
├─ CodexUsageCenter/                  WinUI 3 界面与 ViewModels
├─ CodexUsageCenter.Domain/           Token、定价和设置模型
├─ CodexUsageCenter.Application/      查询与应用服务
├─ CodexUsageCenter.Infrastructure/   JSONL、SQLite、定价和汇率
├─ CodexUsageCenter.Tests/            单元与集成测试
└─ components/LiquidGlass.WinUI3/     可复用玻璃组件、Gallery 和测试
```

## 当前边界

- 只索引本机 Codex JSONL 日志。
- 不读取 OpenAI Usage/Billing API。
- 不提供多设备同步。
- 费用始终是当前用户价格表下的估算值。
- 若外部工具改写已经消费过的 JSONL 中段，需要手动重建索引；普通追加和归档移动
  仍然增量处理。
- 重建按来源文件提交；若中途被终止，再次执行重建即可恢复完整索引。

## 许可证

CodexUsageCenter 与 LiquidGlass.WinUI3 均采用 [MIT License](LICENSE)。第三方
软件和数据源继续适用各自条款，详见
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) 和组件
[第三方声明](components/LiquidGlass.WinUI3/THIRD-PARTY-NOTICES.md)。
