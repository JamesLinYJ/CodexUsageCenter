# Third-Party Notices

CodexUsageCenter 使用或在开发过程中依赖以下第三方项目、软件包和数据源。本文件提供归属与许可证索引；各软件包随附的许可证文本和上游仓库中的许可证文件是其适用条款的权威来源。

## CodexUsageCenter 项目许可

CodexUsageCenter 本身采用根目录 [MIT License](LICENSE)。下列第三方材料仍分别适用其各自许可证与条款。

## 运行时与 UI 依赖

| 组件 | 当前直接引用版本 | 作者/维护者 | 许可证或条款 |
| --- | ---: | --- | --- |
| CommunityToolkit.Mvvm | 8.4.2 | Microsoft / .NET Community Toolkit contributors | [MIT](https://github.com/CommunityToolkit/dotnet/blob/main/License.md) |
| Microsoft.WindowsAppSDK | 2.3.1 | Microsoft | Microsoft Windows App SDK Software License Terms；许可证文件随 [NuGet 包](https://www.nuget.org/packages/Microsoft.WindowsAppSDK/2.3.1) 提供 |
| Microsoft.Graphics.Win2D | 1.4.0 | Microsoft Corporation；Win2D contributors | 上游源码 [MIT License](https://github.com/microsoft/Win2D/blob/winappsdk/main/LICENSE.txt)；另见下方 NuGet 元数据说明 |
| Microsoft.Data.Sqlite | 10.0.10 | Microsoft / .NET contributors | [MIT](https://github.com/dotnet/efcore/blob/main/LICENSE.txt) |
| Microsoft.Extensions.Hosting | 10.0.10 | Microsoft / .NET contributors | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| Microsoft.Extensions.Hosting.Abstractions | 10.0.10 | Microsoft / .NET contributors | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| Microsoft.Extensions.Http | 10.0.10 | Microsoft / .NET contributors | [MIT](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT) |
| SQLitePCLRaw.bundle_e_sqlite3 | 2.1.12 | Eric Sink；Copyright 2014–2024 SourceGear, LLC | [Apache License 2.0](https://github.com/ericsink/SQLitePCL.raw/blob/main/LICENSE.TXT)；[NOTICE](https://github.com/ericsink/SQLitePCL.raw/blob/main/NOTICE.TXT) |
| SQLitePCLRaw.lib.e_sqlite3 | 2.1.12 | Eric Sink；Copyright 2014–2024 SourceGear, LLC | [Apache License 2.0](https://github.com/ericsink/SQLitePCL.raw/blob/main/LICENSE.TXT)；[NOTICE](https://github.com/ericsink/SQLitePCL.raw/blob/main/NOTICE.TXT) |
| SQLite | 随 SQLitePCLRaw 原生包分发 | SQLite authors | [Public Domain](https://www.sqlite.org/copyright.html) |

Microsoft.WindowsAppSDK NuGet 包根目录中的 `license.txt` 包含完整的 Microsoft Windows App SDK Software License Terms。

Microsoft.Graphics.Win2D 1.4.0 的本地 `.nuspec` 将作者和版权方标为 Microsoft，设置了 `requireLicenseAcceptance=true`，但其中旧 Win2D EULA 的 `licenseUrl` 目前会重定向到无关的通用 Windows Web 页面。上表因此提供上游 `winappsdk/main` 分支的 MIT 源码许可证链接；这不应被解读为忽略或覆盖包元数据中的接受要求。正式分发前应向包发布者确认 1.4.0 二进制包适用的完整条款并随产物归档。

SQLitePCLRaw 2.1.12 的包元数据将作者标为 Eric Sink、版权标为 SourceGear, LLC，并以 `Apache-2.0` 为许可证表达式。`SQLitePCLRaw.lib.e_sqlite3` 随包分发的原生 SQLite 引擎本身由 SQLite authors 置于公有领域；SQLitePCLRaw 的托管代码和打包材料仍适用其 Apache-2.0 条款。

## 构建与测试依赖

| 组件 | 当前直接引用版本 | 作者/维护者 | 许可证或条款 |
| --- | ---: | --- | --- |
| Microsoft.Windows.SDK.BuildTools | 10.0.26100.7705 | Microsoft | [Microsoft Windows SDK license terms](https://aka.ms/WinSDKLicenseURL) |
| Microsoft.Windows.SDK.BuildTools.WinApp | 0.3.1 | Microsoft / WinApp CLI contributors | [MIT](https://github.com/microsoft/WinAppCli/blob/main/LICENSE) |
| Microsoft.NET.Test.Sdk | 17.14.1 | Microsoft / VSTest contributors | [MIT](https://github.com/microsoft/vstest/blob/main/LICENSE) |
| xunit | 2.9.3 | xUnit.net contributors | [Apache License 2.0](https://github.com/xunit/xunit/blob/main/LICENSE) |
| xunit.runner.visualstudio | 3.1.4 | xUnit.net contributors | [Apache License 2.0](https://github.com/xunit/visualstudio.xunit/blob/main/LICENSE) |
| coverlet.collector | 6.0.4 | Coverlet contributors | [MIT](https://github.com/coverlet-coverage/coverlet/blob/master/LICENSE) |

NuGet 的传递依赖及其精确解析版本记录在各项目的 `packages.lock.json` 中。重新发布二进制前，应以发布构建实际解析出的依赖图为准重新核对许可证和 notices。本项目的 MSIX 与便携发布物已在 `ThirdPartyLicenses/` 随附 CommunityToolkit、Microsoft.Extensions 和 Windows App SDK 包内可获得的许可证/NOTICE 文本；其余组件的适用条款与固定上游链接列于本文件。

## 汇率数据

自动汇率功能读取 European Central Bank 的每日参考汇率：

- 数据源：[ECB 每日参考汇率 XML](https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml)
- 使用条款：[ECB copyright and legal notices](https://www.ecb.europa.eu/services/disclaimer/html/index.en.html)

ECB 参考汇率仅用于本地费用换算展示，不构成金融建议。

## 模型价格数据

自动定价功能读取 Models.dev 的公开模型目录：

- 数据源：[Models.dev API](https://models.dev/api.json)
- 项目：[anomalyco/models.dev](https://github.com/anomalyco/models.dev)
- 许可证：[MIT License](https://github.com/anomalyco/models.dev/blob/dev/LICENSE)

应用只在本机保留已检测模型的 OpenAI 价格字段。Models.dev 是社区维护的数据源，其价格不等同于 OpenAI 账单或对价格准确性的保证。

## 商标

Microsoft、Windows、WinUI、.NET、OpenAI、Codex 以及其他名称和标识可能是其各自权利人的商标。项目中提及这些名称仅用于说明兼容性和数据来源，不表示获得其认可、赞助或隶属关系。
