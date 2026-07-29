# Install CodexUsageCenter 1.1.0

[简体中文](#安装-codexusagecenter-110) · **English**

## Portable builds

Portable archives do not require certificate installation:

- `CodexUsageCenter-1.1.0-win-x64-portable.zip`
- `CodexUsageCenter-1.1.0-win-arm64-portable.zip`

Extract the archive matching the computer architecture and run
`CodexUsageCenter.exe`. Keep the remaining files beside the executable; WinUI
3 self-contained deployment is not a single-file application.

## MSIXBundle

The bundle is signed with a project-specific self-signed certificate. The
release contains only the public certificate; the temporary private key used
for signing is not distributed.

Open a normal PowerShell window in the download directory and run:

```powershell
Import-Certificate `
  -FilePath .\CodexUsageCenter-local.cer `
  -CertStoreLocation Cert:\CurrentUser\TrustedPeople

Add-AppxPackage `
  -Path .\CodexUsageCenter-1.1.0-x64-arm64.msixbundle
```

Alternatively, import `CodexUsageCenter-local.cer` for the **Current User**
into **Trusted People**, then double-click the bundle.

## Requirements and verification

- Windows 11 22H2, build 22621 or later.
- The bundle contains x64 and ARM64 packages; Windows selects the matching
  architecture.
- Compare every downloaded file with `SHA256SUMS.txt`.
- ARM64 was built and package-structure checked on x64 Windows, but not
  launched on a physical ARM64 device.

The application reads local Codex logs and may contact models.dev once at
startup. Optional non-USD automatic conversion contacts ECB. Neither request
contains logs, Tokens, session identifiers, or local paths.

---

# 安装 CodexUsageCenter 1.1.0

**简体中文** · [English](#install-codexusagecenter-110)

## 便携版

便携压缩包无需安装证书：

- `CodexUsageCenter-1.1.0-win-x64-portable.zip`
- `CodexUsageCenter-1.1.0-win-arm64-portable.zip`

解压与计算机架构匹配的压缩包，运行 `CodexUsageCenter.exe`。请保留可执行文件旁的
其余文件；WinUI 3 自包含发布不是单文件程序。

## MSIXBundle

MSIXBundle 使用项目专用的自签名证书签名。Release 只分发公钥证书；构建期间使用的
临时私钥不会随产物发布。

在下载目录打开普通 PowerShell，运行：

```powershell
Import-Certificate `
  -FilePath .\CodexUsageCenter-local.cer `
  -CertStoreLocation Cert:\CurrentUser\TrustedPeople

Add-AppxPackage `
  -Path .\CodexUsageCenter-1.1.0-x64-arm64.msixbundle
```

也可以双击 `CodexUsageCenter-local.cer`，选择“当前用户 → 受信任的人”，然后双击
MSIXBundle。

## 要求与校验

- Windows 11 22H2（build 22621）或更高版本。
- Bundle 同时包含 x64 与 ARM64，Windows 会选择匹配架构。
- 使用 `SHA256SUMS.txt` 校验所有下载文件。
- ARM64 已在 x64 Windows 上完成构建和包结构检查，但尚未在真实 ARM64 设备上
  启动。

程序会读取本机 Codex 日志，并可能在启动时访问一次 models.dev。可选的非 USD
自动换算会访问 ECB。两类请求都不携带日志、Token、会话标识或本机路径。
