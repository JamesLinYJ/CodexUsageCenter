// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 内置材质角色
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassPreset.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3;

/// <summary>Built-in material roles tuned for common UI surfaces.</summary>
public enum LiquidGlassPreset
{
    /// <summary>A balanced material for dashboard cards and panels.</summary>
    Card = 0,
    /// <summary>A slightly denser material for data-heavy surfaces.</summary>
    Dense = 1,
    /// <summary>A thicker, more refractive material for compact controls.</summary>
    Pill = 2
}
