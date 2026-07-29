// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 渲染表面不可变快照
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Rendering/LiquidGlassSurfaceSnapshot.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3.18118；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

using System.Numerics;

namespace LiquidGlass.WinUI3.Rendering;

internal readonly record struct LiquidGlassSurfaceSnapshot(
    Vector4 Bounds,
    Vector4 ClipBounds,
    Vector4 CornerRadii,
    LiquidGlassMaterial Material,
    float Interaction,
    float RasterizationScale)
{
    public float CornerRadius =>
        MathF.Max(
            MathF.Max(CornerRadii.X, CornerRadii.Y),
            MathF.Max(CornerRadii.Z, CornerRadii.W));
}
