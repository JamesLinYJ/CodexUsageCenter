// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 窗口背板预设
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassBackdropPresets.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.0；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：提供与应用业务无关的局部玻璃染色组合；预设不会改变整窗 HostBackdrop。

using Windows.UI;

namespace LiquidGlass.WinUI3;

/// <summary>Ready-to-use local glass tint profiles.</summary>
public static class LiquidGlassBackdropPresets
{
    /// <summary>Gets a clear glass profile without tint.</summary>
    public static LiquidGlassOptions Clear { get; } = new()
    {
        BackdropTintOpacity = 0d
    };

    /// <summary>Gets the balanced translucent control-surface profile.</summary>
    public static LiquidGlassOptions Balanced { get; } = new()
    {
        BackdropTintOpacity = 0.02d,
        BackdropTintColor = Color.FromArgb(255, 8, 24, 36)
    };

    /// <summary>Gets a stronger immersive control-center profile.</summary>
    public static LiquidGlassOptions Immersive { get; } = new()
    {
        BackdropTintOpacity = 0.04d,
        BackdropTintColor = Color.FromArgb(255, 5, 18, 31)
    };
}
