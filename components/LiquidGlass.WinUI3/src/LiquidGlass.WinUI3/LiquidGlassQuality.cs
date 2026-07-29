// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 渲染质量级别
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassQuality.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3;

/// <summary>Controls the live renderer's frame rate and sampling cost.</summary>
public enum LiquidGlassQuality
{
    /// <summary>Lets the component choose a balanced quality level.</summary>
    Auto = 0,
    /// <summary>Prioritizes visual fidelity and a 60 FPS interaction budget.</summary>
    High = 1,
    /// <summary>Reduces update frequency to conserve power.</summary>
    EnergySaver = 2
}
