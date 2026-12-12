<p align="center">
  <img src="CodexUsageCenter/Assets/Square150x150Logo.scale-200.png" width="112" height="112" alt="">
</p>

<h1 align="center">CodexUsageCenter</h1>

<p align="center">
  Track local Codex tokens, cache hits and estimated costs on Windows 11.<br>
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="https://github.com/JamesLinYJ/CodexUsageCenter/releases/tag/v1.1.0">Release notes</a> ·
  <a href="#accounting-model">How totals work</a> ·
  <a href="#build">Build from source</a> ·
  <a href="components/LiquidGlass.WinUI3/README.md">LiquidGlass.WinUI3</a>
</p>

The app indexes local Codex JSONL logs. No OpenAI API key is required.
**Estimates are not invoices.** The app applies your current prices to past usage.
Missing logs, price changes, plans, credits, discounts, taxes and rounding can make the estimate differ from your bill.

## Install

**Windows 11 22H2 (build 22621) or later.** For a first run, choose the portable ZIP for your processor.
Extract the whole archive and run `CodexUsageCenter.exe` alongside the other files. No certificate is needed for the ZIPs.

| Download · v1.1.0 | Choose this for | Size |
| --- | --- | ---: |
| [x64 portable ZIP](https://github.com/JamesLinYJ/CodexUsageCenter/releases/download/v1.1.0/CodexUsageCenter-1.1.0-win-x64-portable.zip) | Intel or AMD x64 PCs | 91.6 MiB |
| [ARM64 portable ZIP](https://github.com/JamesLinYJ/CodexUsageCenter/releases/download/v1.1.0/CodexUsageCenter-1.1.0-win-arm64-portable.zip) | Windows on Arm PCs | 88.8 MiB |
| [MSIX bundle](https://github.com/JamesLinYJ/CodexUsageCenter/releases/download/v1.1.0/CodexUsageCenter-1.1.0-x64-arm64.msixbundle) | A packaged install on either architecture | 183.9 MiB |

Compare the download against [SHA256SUMS.txt](https://github.com/JamesLinYJ/CodexUsageCenter/releases/download/v1.1.0/SHA256SUMS.txt) before opening it.
The MSIX bundle uses a project-specific self-signed certificate. See [INSTALL.md](INSTALL.md) for the trust and installation steps,
or check [the latest release](https://github.com/JamesLinYJ/CodexUsageCenter/releases/latest) for updates.

## First run

The app scans local logs on startup. The navigation and settings labels are in Chinese.

| What you see | Where to look |
| --- | --- |
| An empty dashboard | Open **设置** (Settings). Set **日志根目录** to the parent of `sessions` and `archived_sessions`, usually `%USERPROFILE%\.codex`. Select **重新扫描** to rescan. |
| Tokens, but a dash for cost | Check **模型定价** (Model pricing). An unknown price is not zero. Prices are in US dollars per million tokens. |
| New sessions are missing | Check **自动同步新增日志** (Auto-sync new logs) and **上次成功同步** (Last successful sync). |

## How it works

- **Local-first analysis.** Prompt text, response text, and tool payloads are
  not copied into the usage database.
- **Incremental indexing.** Per-file byte cursors avoid repeatedly parsing a
  large Codex history.
- **Precise Token accounting.** Token values use checked `ulong` arithmetic
  and an eight-byte big-endian SQLite BLOB representation across the complete
  `UInt64` range.
- **Editable cost model.** Prices are stored per model for fresh input, cache
  reads, cache writes, and output. Unknown prices remain unknown rather than
  being treated as zero.
- **USD by default.** Manual exchange rates and cached ECB daily reference
  rates are available for non-USD display.
- **Reusable Windows glass.** The repository contains
  [`LiquidGlass.WinUI3`](components/LiquidGlass.WinUI3/README.md), an
  independently buildable WinUI 3 component used by every dashboard surface.

## Application

The four pages cover different levels of detail:

1. **Overview (概览):** usage events, token totals, estimated cost, trends,
   model distribution, recent calls, and recent records.
2. **Requests (调用统计):** date, model, and session filters with detail views and
   pagination.
3. **Tokens:** input, cache, output, and reasoning trends with model
   comparisons.
4. **Settings (设置):** log locations, synchronization state, prices, exchange
   rates, theme, glass quality, frame-rate policy, and data management.

The top-level window retains the native Windows caption buttons, Snap Layout,
keyboard behavior, DPI scaling, light/dark/system themes, and high-contrast
resources.

## Data flow

```mermaid
flowchart LR
    A["Codex JSONL logs"] --> B["Incremental parser"]
    B --> C["Stable event-key deduplication"]
    C --> D["SQLite events and hourly model rollups"]
    D --> E["Asynchronous dashboard queries"]
    F["models.dev price catalog"] --> G["Detected-model price cache"]
    H["ECB daily rates"] --> I["24-hour exchange-rate cache"]
    G --> E
    I --> E
```

By default, the importer reads:

```text
%USERPROFILE%\.codex\sessions\YYYY\MM\DD\*.jsonl
%USERPROFILE%\.codex\archived_sessions\*.jsonl
```

It recognizes `session_meta`, `turn_context`, and
`event_msg/token_count`, including cumulative `total_token_usage` and
per-event `last_token_usage`. Stable event keys and database constraints
deduplicate repeated scans, forks, and active-session moves into the archive.
An incomplete final JSONL line remains pending until more bytes arrive.

Only usage events that can be associated with valid session metadata are
counted. The displayed event count is therefore not an HTTP request count,
billing request count, session count, or turn count.

## Accounting model

**Example:** A log records 12,000 input tokens (9,000 cache reads and 500 cache writes)
and 2,000 output tokens, including 600 reasoning tokens. That gives **2,500 fresh input tokens**,
a **75% cache hit rate** and **14,000 total tokens**. The 600 reasoning tokens are already in the output.

| Metric | Definition |
| --- | --- |
| Fresh input | `max(input total - cache read - cache write, 0)` |
| Total tokens | `input total + output` |
| Cache hit rate | `cache read / input total`; unavailable when input is zero |
| Estimated cost | `(fresh × input price + cache read × cache-read price + cache write × cache-write price + output × output price) / 1,000,000` |
| Estimated cache saving | `max(all input at regular input price - actual input-side estimate, 0)` |

All Token fields use `System.UInt64`. Arithmetic runs in checked contexts; an
overflow aborts the current import transaction instead of wrapping. SQLite
`INTEGER` cannot represent the full unsigned range, so Token values are stored
as fixed-length, eight-byte, big-endian BLOBs with length constraints. Money,
prices, and exchange rates use `decimal`.

Derived cost is not persisted with an event. Editing a price or exchange rate
therefore re-estimates historical data immediately.

## Prices and exchange rates

- USD is the default display currency.
- At startup, the app requests the [models.dev catalog](https://models.dev/api.json)
  at most once. It skips the request if no known model names are available
  and keeps only prices that match the local index.
- A manually edited model price takes precedence over synchronized data.
- If models.dev omits a cache-read or cache-write price, the application uses
  the regular input price for that field rather than assuming free Tokens.
- Network timeouts are eight seconds. A failed refresh keeps the last matching
  cache when one exists.
- Manual rates mean `1 USD = X target currency`.
- Automatic non-USD conversion uses
  [ECB daily reference rates](https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml)
  through EUR and caches the result for 24 hours.
- Displaying USD does not require an ECB request.

models.dev is community-maintained. Neither synchronized prices nor the
resulting estimates are guaranteed to match OpenAI billing.

## LiquidGlass.WinUI3

CodexUsageCenter uses one `LiquidGlassHost` for the complete window. Cards,
dense data panels, filters, buttons, tooltips, and the moving navigation lens
register as `Card`, `Dense`, or `Pill` surfaces.

The current production renderer stays within DWM and Windows Composition:

```text
DWM HostBackdrop
  → CompositionBackdropBrush
  → per-surface GaussianBlurEffect
  → rounded clipping, tint, rim highlight, inner/outer shadow, interaction
  → normal XAML content
```

This backend does not read HostBackdrop or desktop pixels into application
memory. It also does not claim per-pixel HLSL displacement or independent RGB
channel refraction for the production Composition path. HLSL and Direct3D 11
code retained in the component is not selected automatically by
`LiquidGlassHost`.

During v1.1.0 validation, ordinary desktop capture preserved the
complete live window without a screenshot mode. That observation is a tested
behavior, not a promise that every Windows, driver, remote-session, or capture
combination will composite DWM backdrops identically. High-contrast mode
preserves system colors, while Remote Desktop reports the live material as
unavailable rather than silently changing rendering contracts.

See the component [README](components/LiquidGlass.WinUI3/README.md) and
[Chinese README](components/LiquidGlass.WinUI3/README.zh-CN.md) for its public
API, package layout, and lifecycle contract.

## Privacy boundary

- Codex source logs are opened read-only and are never modified.
- The database excludes prompt text, response text, and tool-input bodies.
- Stored metadata includes timestamps, session/rollout identifiers, model
  names, Token values, source-file paths, file cursors, fingerprints,
  synchronization state, and compact error summaries.
- Source paths and diagnostics can reveal a Windows account name or directory
  layout. The application data directory should therefore be treated as
  private.
- Runtime network access is limited to at most one models.dev catalog request per
  startup and optional ECB reference-rate requests. Neither request contains
  local logs, Tokens, session identifiers, paths, or detected model names.
- No OpenAI API key is required.

With package identity, data is stored under the MSIX `LocalState` directory.
Without package identity, the fallback is
`%LOCALAPPDATA%\CodexUsageCenter`. Principal files are:

```text
usage.db
settings.json
model-prices.json
models-dev-prices-cache.json
ecb-rates.json
diagnostics.log
```

## Requirements

- Windows 11 22H2, build 22621 or later
- x64 or ARM64
- For source builds: .NET SDK 10.0.202 and Visual Studio 2026/Build Tools 18.x
  with the Windows App SDK workload

The application targets .NET 10 and Windows App SDK 2.3.1. The reusable glass
component targets .NET 8 so it can be consumed by .NET 8–10 WinUI 3
applications.

## Build

Open `CodexUsageCenter.slnx` in Visual Studio, select `x64` or `ARM64`, and
start the `CodexUsageCenter` project. From PowerShell:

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

The commands above target x64. For ARM64, replace `Platform=x64` with `Platform=ARM64` and `win-x64` with `win-arm64` throughout.

The first restore requires NuGet access. `dotnet run` can require Windows
Developer Mode for debug package-identity registration.

## Test and validation

```powershell
dotnet test .\CodexUsageCenter.Tests\CodexUsageCenter.Tests.csproj `
  -c Debug

dotnet test `
  .\components\LiquidGlass.WinUI3\tests\LiquidGlass.WinUI3.Tests\LiquidGlass.WinUI3.Tests.csproj `
  -c Debug `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64
```

The [v1.1.0 release](https://github.com/JamesLinYJ/CodexUsageCenter/releases/tag/v1.1.0) reports the following checks for that build:

- 93/93 application/domain/infrastructure tests passing;
- 55/55 component and shader-contract tests passing;
- x64 and ARM64 Release builds completing with zero warnings and zero errors;
- a responsive x64 portable app and Gallery.

ARM64 was built and package-structure checked on x64 Windows, but it was not
launched on a physical ARM64 Windows device. Automated tests use synthetic
JSONL data and do not prove compatibility with every future Codex log format
or the performance of every multi-gigabyte history.

## Repository layout

```text
CodexUsageCenter.slnx
├─ CodexUsageCenter/                  WinUI 3 UI and ViewModels
├─ CodexUsageCenter.Domain/           Token, pricing, and settings models
├─ CodexUsageCenter.Application/      queries and application services
├─ CodexUsageCenter.Infrastructure/   JSONL, SQLite, pricing, and exchange rates
├─ CodexUsageCenter.Tests/            unit and integration tests
└─ components/LiquidGlass.WinUI3/     reusable glass component, Gallery, tests
```

## Boundaries

- Only local Codex JSONL logs are indexed.
- OpenAI Usage/Billing APIs are not queried.
- Multi-device synchronization is not provided.
- Cost remains an estimate under the current user price book.
- Mid-file rewrites of already consumed JSONL regions require a manual index
  rebuild; ordinary append and archive moves are incremental.
- A rebuild commits per source file. If interrupted, running the rebuild again
  restores a complete index.

## License

CodexUsageCenter and LiquidGlass.WinUI3 are available under the
[MIT License](LICENSE). Third-party software and data sources retain their own
terms; see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and the component
[third-party notices](components/LiquidGlass.WinUI3/THIRD-PARTY-NOTICES.md).
