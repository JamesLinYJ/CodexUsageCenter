# LiquidGlass.WinUI3

**简体中文** · [English](README.md)

LiquidGlass.WinUI3 是面向 Windows 11 的可复用 WinUI 3 实时背景玻璃组件。组件
负责 DWM/Windows Composition 生命周期；普通 XAML 继续负责内容、输入、辅助功能
和布局。

组件目前与 CodexUsageCenter 位于同一仓库，但拥有独立解决方案、Gallery、测试、
MIT 许可证和按 RID 分发的 NuGet 包结构。

## 渲染契约

生产后端只使用公开 Windows Composition API：

```text
DWM HostBackdrop
  → CompositionBackdropBrush
  → 每个表面的 GaussianBlurEffect
  → 圆角裁剪
  → 染色、边缘高光、内外阴影和指针响应
  → XAML 内容
```

HostBackdrop 和桌面像素不会被读回应用内存。生产 Composition 后端不执行逐像素
HLSL 位移，也不做独立 RGB 通道折射。`RefractionAmount` 和
`ChromaticAberration` 仍作为跨后端材质请求保留；当前后端只保留深度造型，不应用
这两项采样效果。包内 HLSL 与 Direct3D 11 代码不会被 `LiquidGlassHost` 自动选择。

在发布验证所用 Windows 环境中，普通桌面截图能够保留完整实时窗口，不需要冻结或
替换材质。这是实测结果而不是平台级保证；Windows 版本、显卡驱动、远程会话策略和
捕获程序都可能影响结果。

## 公开控件

- `LiquidGlassHost`：拥有窗口背景、渲染器、表面注册和清理流程。
- `LiquidGlassSurface`：包裹任意 XAML 内容。
- `LiquidGlass` 附加属性：给现有 `FrameworkElement` 添加玻璃材质。
- `LiquidGlassMaterial`：描述模糊、染色、高光、阴影和跨后端光学请求。
- `LiquidGlassPresets.Card`、`Dense`、`Pill`：稳定的预设角色。
- `LiquidGlassOptions`：控制质量、更新率和宿主级染色。
- `LiquidGlassCaptureStatus`：报告生命周期和渲染状态。

## 引用包

`0.1.0` 版本以 `.nupkg` 形式随
[CodexUsageCenter v1.1.0 Release](https://github.com/JamesLinYJ/CodexUsageCenter/releases/tag/v1.1.0)
分发。在包发布到 NuGet 源之前，可以把下载目录作为本地源：

```powershell
dotnet add package LiquidGlass.WinUI3 `
  --version 0.1.0 `
  --source .\local-feed
```

引用方需要面向 Windows 11 build 22621 或更高版本，并明确选择 `x64` 或
`ARM64`。

## 快速开始

把完整窗口内容放入一个宿主：

```xml
<Window
    x:Class="Sample.MainWindow"
    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
    xmlns:lg="using:LiquidGlass.WinUI3">
    <lg:LiquidGlassHost x:Name="GlassHost">
        <Grid>
            <lg:LiquidGlassSurface
                CornerRadius="24"
                IsInteractive="True"
                Preset="Card">
                <TextBlock Text="Live backdrop glass" />
            </lg:LiquidGlassSurface>
        </Grid>
    </lg:LiquidGlassHost>
</Window>
```

宿主加载后附加窗口：

```csharp
private async void OnRootLoaded(object sender, RoutedEventArgs args)
{
    await GlassHost.AttachAsync(this);
}
```

现有控件可以直接使用附加属性：

```xml
<Button
    Content="Continue"
    lg:LiquidGlass.CornerRadius="18"
    lg:LiquidGlass.IsEnabled="True"
    lg:LiquidGlass.IsInteractive="True"
    lg:LiquidGlass.Preset="Pill" />
```

`LiquidGlassHost` 会监听窗口的 `Closed` 事件。如果应用需要提前结束渲染器生命
周期，应显式调用：

```csharp
await GlassHost.DisposeAsync();
```

## 材质语义

| 属性 | 当前 Composition 行为 |
| --- | --- |
| `BlurRadius` | 局部背景的高斯模糊量 |
| `TintOpacity` | 单个表面的染色贡献 |
| `HighlightOpacity` | 边缘和指针光泽强度 |
| `ShadowOpacity` | 光学悬浮阴影及可选内部深度 |
| `RefractionHeight` | 边缘厚度、阴影深度和光学造型 |
| `RefractionAmount` | 保留请求；当前后端不做像素位移 |
| `ChromaticAberration` | 保留请求；当前后端不做 RGB 采样分离 |
| `DepthEffect` | 启用内部深度处理 |

材质是不可变 record。渲染器会在应用前规范化非有限值和越界值。

## 运行时与辅助功能

- 高对比度模式保留系统颜色，并将实时玻璃报告为不可用。
- 远程桌面无法提供可靠的窗口后方采样，因此会报告渲染器不可用。
- 组件跟踪 ScrollViewer 祖先，使表面随视口正确裁剪和移动。
- DPI 与 XAML Root 变化会更新渲染器，不会重新附加宿主。
- 诊断默认关闭；组件不会自行创建日志，也不存储捕获像素或 XAML 内容。

应用可以主动接收经过隐私过滤的诊断事件：

```csharp
LiquidGlassDiagnostics.Configure(
    LiquidGlassDiagnosticLevel.Information,
    item => Debug.WriteLine($"[{item.Area}] {item.Message}"));
```

回调可能并发到达，应尽快返回。调用 `LiquidGlassDiagnostics.Disable()` 可以释放
接收器。

## 要求

- Windows 11 22H2（build 22621）或更高版本
- WinUI 3 / Windows App SDK 2.3.1
- .NET 8 或更高版本
- x64 或 ARM64

## 构建与验证

```powershell
dotnet restore .\LiquidGlass.WinUI3.slnx --locked-mode

dotnet build .\LiquidGlass.WinUI3.slnx `
  -c Release `
  -p:Platform=x64 `
  --no-restore

dotnet test .\tests\LiquidGlass.WinUI3.Tests\LiquidGlass.WinUI3.Tests.csproj `
  -c Release `
  -p:Platform=x64 `
  -p:RuntimeIdentifier=win-x64 `
  --no-restore

dotnet build .\LiquidGlass.WinUI3.slnx `
  -c Release `
  -p:Platform=ARM64 `
  -p:RuntimeIdentifier=win-arm64 `
  --no-restore

.\scripts\Pack-NuGet.ps1
```

`Pack-NuGet.ps1` 会生成：

- `ref/` 下的 AnyCPU 引用契约；
- `runtimes/` 下真实的 x64 与 ARM64 实现；
- WinUI PRI/XAML/XBF 资源；
- 使用匿名源码路径的确定性 portable symbols；
- 两种架构的干净 `PackageReference` 消费构建。

发布验证已通过 55 项组件测试和两种架构的包消费构建。ARM64 已在 x64 Windows
上完成构建与检查，但尚未在真实 ARM64 设备上启动。

## 许可证

LiquidGlass.WinUI3 采用 [MIT License](LICENSE)。第三方包继续适用各自条款，详见
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
