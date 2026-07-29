// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - Windows 独立光学数学回归
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.Tests/LiquidGlassOpticsMathTests.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：以 CPU 参考实现锁定圆角矩形距离场、解析法线、受控球面斜率、
// 安全归一化和 RGB 三通道独立采样的不变量。

using System.Numerics;

namespace LiquidGlass.WinUI3.Tests;

public sealed class LiquidGlassOpticsMathTests
{
    private static readonly Vector2 HalfSize = new(50f, 30f);
    private const float Radius = 10f;

    [Theory]
    [InlineData(0f, 0f, -30f)]
    [InlineData(50f, 0f, 0f)]
    [InlineData(55f, 0f, 5f)]
    [InlineData(0f, -30f, 0f)]
    public void RoundedRectangleDistanceMatchesKnownLocations(
        float x,
        float y,
        float expected)
    {
        float actual = RoundedBoxDistance(
            new Vector2(x, y),
            HalfSize,
            Radius);

        Assert.Equal(expected, actual, 4);
    }

    [Theory]
    [InlineData(49f, 25f)]
    [InlineData(-49f, -25f)]
    [InlineData(49f, 0f)]
    [InlineData(0f, -29f)]
    public void AnalyticGradientAgreesWithCentralDifference(
        float x,
        float y)
    {
        Vector2 point = new(x, y);
        Vector2 analytic = RoundedBoxNormal(
            point,
            HalfSize,
            Radius);
        const float epsilon = 0.001f;
        Vector2 numeric = Vector2.Normalize(new Vector2(
            (RoundedBoxDistance(
                point + new Vector2(epsilon, 0f),
                HalfSize,
                Radius) -
             RoundedBoxDistance(
                point - new Vector2(epsilon, 0f),
                HalfSize,
                Radius)) / (2f * epsilon),
            (RoundedBoxDistance(
                point + new Vector2(0f, epsilon),
                HalfSize,
                Radius) -
             RoundedBoxDistance(
                point - new Vector2(0f, epsilon),
                HalfSize,
                Radius)) / (2f * epsilon)));

        Assert.InRange(Vector2.Distance(analytic, numeric), 0f, 0.002f);
        Assert.Equal(1f, analytic.Length(), 4);
    }

    [Fact]
    public void ControlledSphereSlopeSeparatesCenterAndRim()
    {
        Assert.Equal(0f, ControlledSphereSlope(0f), 6);
        Assert.Equal(
            0.5f * MathF.Sqrt(0.36f) /
                MathF.Sqrt(0.84f),
            ControlledSphereSlope(0.5f),
            6);
        Assert.Equal(1f, ControlledSphereSlope(1f), 6);
        Assert.Equal(0f, ControlledSphereSlope(-1f), 6);
        Assert.Equal(1f, ControlledSphereSlope(2f), 6);

        float previous = 0f;
        for (int index = 1; index <= 16; index++)
        {
            float current =
                ControlledSphereSlope(index / 16f);
            Assert.True(current > previous);
            previous = current;
        }
    }

    [Theory]
    [InlineData(-1f, -1f, 8f)]
    [InlineData(1f, -1f, 12f)]
    [InlineData(1f, 1f, 16f)]
    [InlineData(-1f, 1f, 20f)]
    public void CornerRadiusUsesCenteredQuadrantOrder(
        float x,
        float y,
        float expected)
    {
        float actual = SelectCornerRadius(
            new Vector2(x, y),
            new Vector4(8f, 12f, 16f, 20f),
            legacyRadius: 24f,
            HalfSize);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void LegacyCornerRadiusFallbackIsClampedToHalfSize()
    {
        float radius = SelectCornerRadius(
            new Vector2(-1f, -1f),
            Vector4.Zero,
            legacyRadius: 80f,
            HalfSize);

        Assert.Equal(30f, radius);
    }

    [Fact]
    public void SafeNormalizationKeepsDepthEffectSingularityFinite()
    {
        Vector2 normalized = SafeNormalize(Vector2.Zero);

        Assert.True(float.IsFinite(normalized.X));
        Assert.True(float.IsFinite(normalized.Y));
        Assert.Equal(Vector2.Zero, normalized);
    }

    [Fact]
    public void CenterIsUnshiftedWhileBoundaryUsesFullDisplacement()
    {
        Vector2 centerOffset = ResolveOpticalOffset(
            signedDistance: -12f,
            refractionHeight: 12f,
            refractionAmount: 22f,
            gradient: Vector2.UnitX);
        Vector2 boundaryOffset = ResolveOpticalOffset(
            signedDistance: 0f,
            refractionHeight: 12f,
            refractionAmount: 22f,
            gradient: Vector2.UnitX);

        Assert.Equal(Vector2.Zero, centerOffset);
        Assert.Equal(new Vector2(-22f, 0f), boundaryOffset);
    }

    [Fact]
    public void RgbDispersionSamplesEachChannelAtItsOwnPosition()
    {
        List<float> positions = [];
        Vector3 Sample(float position)
        {
            positions.Add(position);
            return new Vector3(
                1f + position,
                2f + position,
                3f + position);
        }

        Vector3 color = ComposeRgbChannels(Sample);

        Assert.Equal(
            new[] { -0.78f, 0f, 1f },
            positions);
        Assert.Equal(0.22f, color.X, 5);
        Assert.Equal(2f, color.Y, 5);
        Assert.Equal(4f, color.Z, 5);
    }

    private static float RoundedBoxDistance(
        Vector2 point,
        Vector2 halfSize,
        float radius)
    {
        Vector2 straightHalfSize =
            Vector2.Max(
                halfSize - new Vector2(radius),
                Vector2.Zero);
        Vector2 boxCoordinates =
            Vector2.Abs(point) - straightHalfSize;
        float outsideLength =
            Vector2.Max(boxCoordinates, Vector2.Zero).Length();
        float insideSlab =
            MathF.Min(
                MathF.Max(
                    boxCoordinates.X,
                    boxCoordinates.Y),
                0f);
        return outsideLength + insideSlab - radius;
    }

    private static Vector2 RoundedBoxNormal(
        Vector2 point,
        Vector2 halfSize,
        float radius)
    {
        Vector2 straightHalfSize =
            Vector2.Max(
                halfSize - new Vector2(radius),
                Vector2.Zero);
        Vector2 boxCoordinates =
            Vector2.Abs(point) - straightHalfSize;
        Vector2 outsideVector =
            Vector2.Max(boxCoordinates, Vector2.Zero);
        Vector2 quadrantSign = new(
            point.X < 0f ? -1f : 1f,
            point.Y < 0f ? -1f : 1f);
        if (outsideVector.LengthSquared() > 0.000001f)
        {
            return quadrantSign *
                Vector2.Normalize(outsideVector);
        }

        return boxCoordinates.X > boxCoordinates.Y
            ? new Vector2(quadrantSign.X, 0f)
            : new Vector2(0f, quadrantSign.Y);
    }

    private static float ControlledSphereSlope(
        float normalizedRadius)
    {
        const float curvature = 0.64f;
        float radius =
            Math.Clamp(normalizedRadius, 0f, 1f);
        return radius *
            MathF.Sqrt(1f - curvature) /
            MathF.Sqrt(
                MathF.Max(
                    1f - curvature * radius * radius,
                    0.0001f));
    }

    private static float SelectCornerRadius(
        Vector2 localPoint,
        Vector4 cornerRadii,
        float legacyRadius,
        Vector2 halfSize)
    {
        Vector4 radii = Vector4.Max(cornerRadii, Vector4.Zero);
        float maximumRadius = MathF.Max(
            MathF.Max(radii.X, radii.Y),
            MathF.Max(radii.Z, radii.W));
        if (maximumRadius <= 0.0001f)
        {
            radii = new Vector4(MathF.Max(legacyRadius, 0f));
        }

        float radius = localPoint.Y < 0f
            ? localPoint.X < 0f ? radii.X : radii.Y
            : localPoint.X < 0f ? radii.W : radii.Z;
        return MathF.Min(radius, MathF.Min(halfSize.X, halfSize.Y));
    }

    private static Vector2 NormalizeOr(
        Vector2 value,
        Vector2 fallback)
    {
        Vector2 normalized = SafeNormalize(value);
        if (normalized.LengthSquared() > 0.5f)
        {
            return normalized;
        }

        Vector2 normalizedFallback = SafeNormalize(fallback);
        return normalizedFallback.LengthSquared() > 0.5f
            ? normalizedFallback
            : new Vector2(0f, -1f);
    }

    private static Vector2 SafeNormalize(Vector2 value) =>
        value.LengthSquared() > 0.000001f
            ? Vector2.Normalize(value)
            : Vector2.Zero;

    private static Vector2 ResolveOpticalOffset(
        float signedDistance,
        float refractionHeight,
        float refractionAmount,
        Vector2 gradient)
    {
        float interiorDepth = -MathF.Min(signedDistance, 0f);
        if (refractionHeight <= 0.0001f ||
            refractionAmount <= 0.0001f ||
            interiorDepth >= refractionHeight)
        {
            return Vector2.Zero;
        }

        float rimPosition =
            Math.Clamp(1f - interiorDepth / refractionHeight, 0f, 1f);
        return -ControlledSphereSlope(rimPosition) *
            refractionAmount *
            NormalizeOr(gradient, Vector2.Zero);
    }

    private static Vector3 ComposeRgbChannels(
        Func<float, Vector3> sample)
    {
        Vector3 redSample = sample(-0.78f);
        Vector3 greenSample = sample(0f);
        Vector3 blueSample = sample(1f);
        return new Vector3(
            redSample.X,
            greenSample.Y,
            blueSample.Z);
    }
}
