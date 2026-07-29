// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 预调光学材质
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassPresets.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3;

/// <summary>Default liquid-glass materials.</summary>
public static class LiquidGlassPresets
{
    /// <summary>Gets the balanced dashboard-card material.</summary>
    public static LiquidGlassMaterial Card { get; } = new()
    {
        RefractionHeight = 12d,
        RefractionAmount = 22d,
        BlurRadius = 8d,
        ChromaticAberration = 0.8d,
        TintOpacity = 0.035d,
        HighlightOpacity = 0.76d,
        ShadowOpacity = 0.2d
    };

    /// <summary>Gets the data-dense panel material.</summary>
    public static LiquidGlassMaterial Dense { get; } = new()
    {
        RefractionHeight = 8d,
        RefractionAmount = 14d,
        BlurRadius = 10d,
        ChromaticAberration = 0.5d,
        TintOpacity = 0.055d,
        HighlightOpacity = 0.62d,
        ShadowOpacity = 0.18d
    };

    /// <summary>Gets the thick compact-control material.</summary>
    public static LiquidGlassMaterial Pill { get; } = new()
    {
        RefractionHeight = 16d,
        RefractionAmount = 28d,
        BlurRadius = 6d,
        ChromaticAberration = 1.1d,
        TintOpacity = 0.025d,
        HighlightOpacity = 0.86d,
        ShadowOpacity = 0.24d
    };

    /// <summary>Resolves a built-in role to its immutable material.</summary>
    public static LiquidGlassMaterial Get(LiquidGlassPreset preset) =>
        preset switch
        {
            LiquidGlassPreset.Dense => Dense,
            LiquidGlassPreset.Pill => Pill,
            _ => Card
        };
}
