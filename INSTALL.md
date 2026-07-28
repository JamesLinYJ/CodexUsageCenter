# Codex 用量中心安装

## 推荐：MSIXBundle

发布包使用项目专用的自签名证书。构建完成后，签名私钥已销毁；Windows 仍需先信任随附的公钥证书，才能安装该包。

在交付目录打开普通 PowerShell（通常不需要管理员权限），运行：

```powershell
Import-Certificate `
  -FilePath .\CodexUsageCenter-local.cer `
  -CertStoreLocation Cert:\CurrentUser\TrustedPeople

Add-AppxPackage `
  -Path .\CodexUsageCenter-1.0.0-x64-arm64.msixbundle
```

也可以先双击 `CodexUsageCenter-local.cer`，将证书安装到“当前用户 → 受信任的人”，再双击 `.msixbundle`。

## 免安装：x64 便携版

如果不想修改证书信任，解压 `CodexUsageCenter-1.0.0-win-x64-portable.zip`，直接运行其中的 `CodexUsageCenter.exe`。便携版仅适用于 x64 Windows。

## 系统要求

- Windows 11 22H2（build 22621）或更高版本。
- MSIXBundle 包含 x64 与 ARM64 两种架构；Windows 会自动选择匹配的版本。
- ARM64 构建已完成静态打包验证，但未在 ARM64 实机启动验证。

## 数据与联网

- 默认只读取当前用户的 `%USERPROFILE%\.codex\sessions` 与 `archived_sessions`。
- 不保存提示词、回复正文或工具输入正文。
- 每次启动会访问一次 `https://models.dev/api.json`，只在本地保留已检测模型的价格；请求不携带日志、Token 或本机模型名。
- 启用自动汇率且目标货币不是 USD 时，应用还会访问 ECB 每日参考汇率。
