// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 捕获生命周期状态
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassCaptureState.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3;

/// <summary>Current state of the live desktop capture pipeline.</summary>
public enum LiquidGlassCaptureState
{
    /// <summary>The host has not attached a renderer.</summary>
    Detached = 0,
    /// <summary>The renderer is acquiring graphics resources.</summary>
    Starting = 1,
    /// <summary>The live renderer is active.</summary>
    Active = 2,
    /// <summary>The requested renderer is unavailable in this environment.</summary>
    Unavailable = 3,
    /// <summary>The renderer stopped because of an error.</summary>
    Faulted = 4,
    /// <summary>The host and its resources have been disposed.</summary>
    Disposed = 5
}
