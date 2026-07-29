// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 全局渲染选项
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassOptions.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

using Windows.UI;

namespace LiquidGlass.WinUI3;

/// <summary>Global options for a <see cref="LiquidGlassHost"/>.</summary>
public sealed record LiquidGlassOptions
{
    /// <summary>Gets the renderer quality and power policy.</summary>
    public LiquidGlassQuality Quality { get; init; } = LiquidGlassQuality.Auto;

    /// <summary>Gets the maximum rate for pointer and layout updates.</summary>
    public int MaximumFrameRate { get; init; } = 60;

    /// <summary>
    /// Gets the host-level tint contribution applied only inside registered
    /// glass surfaces.
    /// </summary>
    public double BackdropTintOpacity { get; init; } = 0.03d;

    /// <summary>Gets the tint color composited inside registered glass surfaces.</summary>
    public Color BackdropTintColor { get; init; } =
        Color.FromArgb(255, 8, 24, 36);

    internal LiquidGlassOptions Normalize()
    {
        int maximumFrameRate = Math.Clamp(
            MaximumFrameRate,
            15,
            120);
        double backdropTintOpacity =
            double.IsFinite(BackdropTintOpacity)
                ? Math.Clamp(BackdropTintOpacity, 0d, 0.5d)
                : 0.03d;

        if (maximumFrameRate == MaximumFrameRate &&
            backdropTintOpacity == BackdropTintOpacity)
        {
            return this;
        }

        return this with
        {
            MaximumFrameRate = maximumFrameRate,
            BackdropTintOpacity = backdropTintOpacity
        };
    }
}
