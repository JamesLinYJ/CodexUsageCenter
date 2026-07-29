// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 捕获诊断快照
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassCaptureStatus.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3;

/// <summary>Diagnostics reported by the active glass renderer.</summary>
/// <param name="State">The renderer lifecycle state.</param>
/// <param name="AdapterName">
/// The graphics adapter name, or <see cref="string.Empty"/> when the active
/// backend does not expose one.
/// </param>
/// <param name="DisplayName">
/// The display or backdrop source name, or <see cref="string.Empty"/> when it
/// is not available.
/// </param>
/// <param name="FramesPerSecond">
/// The measured frame rate for frame-producing backends; zero otherwise.
/// </param>
/// <param name="IsHdr">Whether the current source is reported as HDR.</param>
/// <param name="Message">An optional human-readable status or failure detail.</param>
public sealed record LiquidGlassCaptureStatus(
    LiquidGlassCaptureState State,
    string AdapterName,
    string DisplayName,
    double FramesPerSecond,
    bool IsHdr,
    string? Message)
{
    /// <summary>Gets an unattached status with no adapter or display data.</summary>
    public static LiquidGlassCaptureStatus Detached { get; } =
        new(LiquidGlassCaptureState.Detached, string.Empty, string.Empty, 0d, false, null);
}
