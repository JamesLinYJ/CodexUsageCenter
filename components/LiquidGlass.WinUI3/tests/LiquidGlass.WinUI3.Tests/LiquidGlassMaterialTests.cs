// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 光学参数契约测试
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.Tests/LiquidGlassMaterialTests.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

namespace LiquidGlass.WinUI3.Tests;

public sealed class LiquidGlassMaterialTests
{
    [Fact]
    public void MaterialDefaultsMatchTheBalancedWindowsGlassProfile()
    {
        var material = new LiquidGlassMaterial();

        Assert.Equal(8d, material.BlurRadius);
        Assert.Equal(12d, material.RefractionHeight);
        Assert.Equal(22d, material.RefractionAmount);
        Assert.Equal(0.8d, material.ChromaticAberration);
        Assert.False(material.DepthEffect);
    }

    [Theory]
    [MemberData(nameof(OpticalPresetDefaults))]
    public void PresetsExposeTheDocumentedOpticalDefaults(
        LiquidGlassMaterial material,
        double expectedBlurRadius,
        double expectedRefractionHeight,
        double expectedRefractionAmount,
        double expectedChromaticAberration)
    {
        Assert.Equal(expectedBlurRadius, material.BlurRadius);
        Assert.Equal(expectedRefractionHeight, material.RefractionHeight);
        Assert.Equal(expectedRefractionAmount, material.RefractionAmount);
        Assert.Equal(
            expectedChromaticAberration,
            material.ChromaticAberration);
        Assert.False(material.DepthEffect);
    }

    public static TheoryData<
        LiquidGlassMaterial,
        double,
        double,
        double,
        double> OpticalPresetDefaults =>
        new()
        {
            {
                LiquidGlassPresets.Card,
                8d,
                12d,
                22d,
                0.8d
            },
            {
                LiquidGlassPresets.Dense,
                10d,
                8d,
                14d,
                0.5d
            },
            {
                LiquidGlassPresets.Pill,
                6d,
                16d,
                28d,
                1.1d
            }
        };

    [Fact]
    public void OptionsDefaultToSixtyFrameWindowsRendering()
    {
        var options = new LiquidGlassOptions();

        Assert.Equal(60, options.MaximumFrameRate);
        Assert.Equal(0.03d, options.BackdropTintOpacity);
        Assert.Equal(
            Windows.UI.Color.FromArgb(255, 8, 24, 36),
            options.BackdropTintColor);
        Assert.Equal(LiquidGlassQuality.Auto, options.Quality);
    }

    [Fact]
    public void PublicEnumValuesAreStable()
    {
        Assert.Equal(0, (int)LiquidGlassPreset.Card);
        Assert.Equal(1, (int)LiquidGlassPreset.Dense);
        Assert.Equal(2, (int)LiquidGlassPreset.Pill);

        Assert.Equal(0, (int)LiquidGlassQuality.Auto);
        Assert.Equal(1, (int)LiquidGlassQuality.High);
        Assert.Equal(2, (int)LiquidGlassQuality.EnergySaver);

        Assert.Equal(0, (int)LiquidGlassCaptureState.Detached);
        Assert.Equal(1, (int)LiquidGlassCaptureState.Starting);
        Assert.Equal(2, (int)LiquidGlassCaptureState.Active);
        Assert.Equal(3, (int)LiquidGlassCaptureState.Unavailable);
        Assert.Equal(4, (int)LiquidGlassCaptureState.Faulted);
        Assert.Equal(5, (int)LiquidGlassCaptureState.Disposed);
    }

    [Fact]
    public void DetachedStatusContainsNoMachineSpecificData()
    {
        LiquidGlassCaptureStatus status = LiquidGlassCaptureStatus.Detached;

        Assert.Equal(LiquidGlassCaptureState.Detached, status.State);
        Assert.Empty(status.AdapterName);
        Assert.Empty(status.DisplayName);
        Assert.Equal(0d, status.FramesPerSecond);
        Assert.False(status.IsHdr);
        Assert.Null(status.Message);
    }

}
