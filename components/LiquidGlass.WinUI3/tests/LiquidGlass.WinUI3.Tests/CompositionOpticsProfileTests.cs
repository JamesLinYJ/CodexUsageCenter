// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - Windows Composition 直接背板测试
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.Tests/CompositionOpticsProfileTests.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.0；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：锁定可截图 Composition 后端的一次直接背板采样、局部高斯模糊、滚动裁剪和交互缩放不变量。

using System.Numerics;
using System.Reflection;
using Microsoft.Graphics.Canvas.Effects;
using Microsoft.UI.Composition;
using Windows.Graphics.Effects;

namespace LiquidGlass.WinUI3.Tests;

public sealed class CompositionOpticsProfileTests
{
    private static readonly Type RendererType =
        typeof(LiquidGlassHost)
            .Assembly
            .GetType(
                "LiquidGlass.WinUI3.Rendering.CompositionBackdropRenderer",
                throwOnError: true)!;

    private static readonly Type SurfaceVisualType =
        typeof(LiquidGlassHost)
            .Assembly
            .GetType(
                "LiquidGlass.WinUI3.Rendering.CompositionBackdropRenderer+SurfaceVisual",
                throwOnError: true)!;

    [Fact]
    public void BackdropBlurGraphUsesOneDirectBackdropInput()
    {
        MethodInfo createGraph = GetRendererStaticMethod(
            "CreateBackdropBlurGraph");
        TestEffectSource source = new();
        GaussianBlurEffect blur =
            Assert.IsType<GaussianBlurEffect>(
                createGraph.Invoke(
                    null,
                    [source]));

        Assert.Equal("GlassBlur", blur.Name);
        Assert.Equal(4f, blur.BlurAmount);
        Assert.Equal(
            EffectBorderMode.Hard,
            blur.BorderMode);
        Assert.Same(source, blur.Source);
    }

    [Fact]
    public void SurfaceVisualOwnsNoBackdropReadbackResources()
    {
        FieldInfo[] fields = SurfaceVisualType.GetFields(
            BindingFlags.Instance |
            BindingFlags.NonPublic);

        Assert.DoesNotContain(
            fields,
            field => ContainsType(
                field.FieldType,
                typeof(CompositionVisualSurface)));
        Assert.DoesNotContain(
            fields,
            field => ContainsType(
                field.FieldType,
                typeof(CompositionSurfaceBrush)));
        Assert.Single(
            fields,
            field => field.FieldType ==
                typeof(CompositionBackdropBrush));
        Assert.Single(
            fields,
            field => field.FieldType ==
                typeof(CompositionEffectBrush));
    }

    [Fact]
    public void RendererHasNoRgbReplacementFactoryState()
    {
        IEnumerable<FieldInfo> allFields =
            RendererType.GetFields(
                    BindingFlags.Instance |
                    BindingFlags.NonPublic)
                .Concat(
                    SurfaceVisualType.GetFields(
                        BindingFlags.Instance |
                        BindingFlags.NonPublic));

        Assert.DoesNotContain(
            allFields,
            field => field.Name.Contains(
                "chromatic",
                StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            RendererType.GetMethods(
                BindingFlags.Static |
                BindingFlags.NonPublic),
            method => method.Name.Contains(
                "ChannelReplacement",
                StringComparison.Ordinal));
    }

    [Fact]
    public void ScrollViewportProducesLocalCompositionInsets()
    {
        MethodInfo calculate = GetSurfaceStaticMethod(
            "CalculateClipInsets");

        Vector4 insets = InvokeVector4(
            calculate,
            new Vector4(20f, 80f, 200f, 120f),
            new Vector4(0f, 100f, 500f, 500f));

        Assert.Equal(
            new Vector4(-20f, 20f, -280f, -400f),
            insets);
    }

    [Fact]
    public void LargerViewportKeepsShadowSpaceOutsideTheSurface()
    {
        MethodInfo calculate = GetSurfaceStaticMethod(
            "CalculateClipInsets");

        Vector4 insets = InvokeVector4(
            calculate,
            new Vector4(100f, 100f, 100f, 100f),
            new Vector4(0f, 0f, 500f, 500f));

        Assert.All(
            new[] { insets.X, insets.Y, insets.Z, insets.W },
            inset => Assert.True(inset < 0f));
    }

    [Theory]
    [InlineData(-1d, 0f)]
    [InlineData(0d, 0f)]
    [InlineData(8d, 8f)]
    [InlineData(32d, 32f)]
    [InlineData(80d, 32f)]
    public void CompositionBlurAmountStaysInSupportedRange(
        double requested,
        float expected)
    {
        MethodInfo normalize = GetSurfaceStaticMethod(
            "NormalizeCompositionBlurAmount");

        Assert.Equal(
            expected,
            InvokeFloat(
                normalize,
                requested));
    }

    [Theory]
    [InlineData(-1f, 1f)]
    [InlineData(0f, 1f)]
    [InlineData(0.5f, 0.994f)]
    [InlineData(1f, 0.988f)]
    [InlineData(2f, 0.988f)]
    public void InteractionScaleIsSmallAndBounded(
        float interaction,
        float expected)
    {
        MethodInfo calculate = GetSurfaceStaticMethod(
            "CalculateInteractionScale");

        Assert.Equal(
            expected,
            InvokeFloat(
                calculate,
                interaction),
            5);
    }

    private static bool ContainsType(
        Type candidate,
        Type forbidden)
    {
        if (candidate == forbidden)
        {
            return true;
        }

        return candidate.HasElementType &&
            candidate.GetElementType() == forbidden;
    }

    private static MethodInfo GetRendererStaticMethod(
        string name) =>
        RendererType.GetMethod(
            name,
            BindingFlags.Static |
                BindingFlags.NonPublic) ??
        throw new InvalidOperationException(
            $"Unable to locate {name}.");

    private static MethodInfo GetSurfaceStaticMethod(
        string name) =>
        SurfaceVisualType.GetMethod(
            name,
            BindingFlags.Static |
                BindingFlags.NonPublic) ??
        throw new InvalidOperationException(
            $"Unable to locate {name}.");

    private static float InvokeFloat(
        MethodInfo method,
        params object[] arguments) =>
        Assert.IsType<float>(
            method.Invoke(
                null,
                arguments));

    private static Vector4 InvokeVector4(
        MethodInfo method,
        params object[] arguments) =>
        Assert.IsType<Vector4>(
            method.Invoke(
                null,
                arguments));

    private sealed class TestEffectSource : IGraphicsEffectSource
    {
    }
}
