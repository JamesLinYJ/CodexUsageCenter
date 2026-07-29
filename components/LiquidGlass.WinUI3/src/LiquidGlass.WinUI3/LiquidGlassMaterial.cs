// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 光学材质参数
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/LiquidGlassMaterial.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3;

/// <summary>
/// Immutable optical parameters for a liquid-glass surface. Distances are in
/// device-independent pixels unless explicitly documented otherwise.
/// </summary>
public sealed record LiquidGlassMaterial
{
    /// <summary>Gets the apparent thickness of the refractive rim in DIPs.</summary>
    public double RefractionHeight { get; init; } = 12d;

    /// <summary>
    /// Gets the requested backdrop displacement in DIPs. A backend without a
    /// readable source texture may retain depth styling without displacement.
    /// </summary>
    public double RefractionAmount { get; init; } = 22d;

    /// <summary>Gets the backdrop blur radius in DIPs.</summary>
    public double BlurRadius { get; init; } = 8d;

    /// <summary>
    /// Gets the requested dimensionless RGB channel-separation intensity.
    /// Backends without independent channel sampling may ignore this value.
    /// </summary>
    public double ChromaticAberration { get; init; } = 0.8d;

    /// <summary>
    /// Gets whether the surface center contributes a radial depth gradient to
    /// the rounded-rectangle boundary normal.
    /// </summary>
    public bool DepthEffect { get; init; }

    /// <summary>Gets the local material tint opacity.</summary>
    public double TintOpacity { get; init; } = 0.08d;

    /// <summary>Gets the Fresnel and pointer-glint opacity.</summary>
    public double HighlightOpacity { get; init; } = 0.72d;

    /// <summary>Gets the optical elevation shadow opacity.</summary>
    public double ShadowOpacity { get; init; } = 0.2d;

    internal LiquidGlassMaterial Normalize()
    {
        double refractionHeight = ClampFinite(
            RefractionHeight,
            0d,
            48d,
            12d);
        double refractionAmount = ClampFinite(
            RefractionAmount,
            0d,
            64d,
            22d);
        double blurRadius = ClampFinite(
            BlurRadius,
            0d,
            32d,
            8d);
        double chromaticAberration = ClampFinite(
            ChromaticAberration,
            0d,
            4d,
            0.8d);
        double tintOpacity = ClampFinite(
            TintOpacity,
            0d,
            0.65d,
            0.08d);
        double highlightOpacity = ClampFinite(
            HighlightOpacity,
            0d,
            1d,
            0.72d);
        double shadowOpacity = ClampFinite(
            ShadowOpacity,
            0d,
            1d,
            0.2d);

        if (refractionHeight == RefractionHeight &&
            refractionAmount == RefractionAmount &&
            blurRadius == BlurRadius &&
            chromaticAberration == ChromaticAberration &&
            tintOpacity == TintOpacity &&
            highlightOpacity == HighlightOpacity &&
            shadowOpacity == ShadowOpacity)
        {
            return this;
        }

        return this with
        {
            RefractionHeight = refractionHeight,
            RefractionAmount = refractionAmount,
            BlurRadius = blurRadius,
            ChromaticAberration = chromaticAberration,
            TintOpacity = tintOpacity,
            HighlightOpacity = highlightOpacity,
            ShadowOpacity = shadowOpacity
        };
    }

    private static double ClampFinite(double value, double minimum, double maximum, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, minimum, maximum) : fallback;
}
