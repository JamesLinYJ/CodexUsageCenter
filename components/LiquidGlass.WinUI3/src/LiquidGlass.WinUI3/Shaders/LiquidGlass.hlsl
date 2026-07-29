// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - Windows 实时玻璃光学着色器
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Shaders/LiquidGlass.hlsl
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1；HLSL Shader Model 5.0
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：按物理像素采样同一 D3D11 设备的可读纹理；以圆角矩形距离场、受控球面
// 斜率和 RGB 独立采样计算折射；提供横向、纵向高斯预滤镜入口。常量缓冲区保持
// 16 字节对齐，输出使用非预乘 alpha。

Texture2D DesktopTexture : register(t0);
Texture2D FilterTexture : register(t1);
SamplerState LinearClampSampler : register(s0);

cbuffer FrameConstants : register(b0)
{
    // xy: client origin in desktop pixels, zw: client size in pixels.
    float4 WindowRect;
    // xy: duplicated output origin, zw: duplicated output size.
    float4 OutputRect;
    // xy: render target size, z: rasterization scale, w: global tint.
    float4 RenderInfo;
    // xy: pointer position in render pixels, z: time, w: live/frozen flag.
    float4 PointerInfo;
    // rgb: theme-aware tint, a: base tint opacity.
    float4 BackdropTint;
    // x: source transfer (0 = SDR sRGB, 1 = linear scRGB), y: HDR output flag.
    // zw: reserved. The render target is always SDR sRGB encoded BGRA.
    float4 SourceColorInfo;
};

cbuffer SurfaceConstants : register(b1)
{
    // xy: surface origin, zw: surface size in render pixels.
    float4 SurfaceBounds;
    // x: legacy uniform radius, y: refraction height, z: refraction amount, w: chromatic aberration.
    float4 SurfaceOptics;
    // x: blur radius, y: tint opacity, z: highlight opacity, w: shadow opacity.
    float4 SurfaceAppearance;
    // x: interaction, y: enabled, z: depth effect, w: filtered source is bound at t1.
    float4 SurfaceInteraction;
    // x: top-left, y: top-right, z: bottom-right, w: bottom-left radius.
    float4 SurfaceCornerRadii;
};

cbuffer BlurConstants : register(b2)
{
    // x: Gaussian sigma in pixels, y: optional cutoff radius in pixels, zw: reserved.
    float4 BlurParameters;
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float2 Uv : TEXCOORD0;
};

VertexOutput VSMain(uint vertexId : SV_VertexID)
{
    VertexOutput output;
    float2 position = float2((vertexId << 1) & 2, vertexId & 2);
    output.Uv = position;
    output.Position = float4(position * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return output;
}

float2 DesktopUv(float2 renderPixel)
{
    float2 desktopPixel = WindowRect.xy + renderPixel;
    return saturate((desktopPixel - OutputRect.xy) / max(OutputRect.zw, 1.0.xx));
}

float3 LinearToSrgb(float3 linearColor)
{
    float3 low = linearColor * 12.92;
    float3 high = 1.055 * pow(max(linearColor, 0.0.xxx), 1.0 / 2.4) - 0.055;
    return lerp(low, high, step(0.0031308.xxx, linearColor));
}

float3 ToneMapScRgbToSdr(float3 linearColor)
{
    // scRGB uses the sRGB/Rec.709 primaries in linear light and permits values
    // outside [0, 1]. Preserve hue while rolling HDR highlights into SDR.
    linearColor = max(linearColor, 0.0.xxx);
    if (SourceColorInfo.y > 0.5)
    {
        float peak = max(max(linearColor.r, linearColor.g), linearColor.b);
        if (peak > 0.9)
        {
            float mappedPeak = 0.9 + 0.1 * (1.0 - exp(-(peak - 0.9) * 8.0));
            linearColor *= mappedPeak / max(peak, 0.0001);
        }
    }

    return LinearToSrgb(saturate(linearColor));
}

float3 DecodeCapturedColor(float3 source)
{
    // A typed DXGI SRV exposes both B8G8R8A8 and R8G8B8A8 as logical RGBA.
    // Manually exchanging red and blue here would corrupt BGRA captures.
    return SourceColorInfo.x > 0.5
        ? ToneMapScRgbToSdr(source)
        : saturate(source);
}

float3 ReadDesktop(float2 uv)
{
    return DecodeCapturedColor(
        DesktopTexture.Sample(LinearClampSampler, uv).rgb);
}

float4 GaussianBlurDesktop(float2 uv, float2 texelStep)
{
    float requestedSigma = max(BlurParameters.x, 0.0);
    float sigma = max(requestedSigma, 0.001);
    float requestedRadius = 0.0;
    if (requestedSigma > 0.001)
    {
        requestedRadius = BlurParameters.y > 0.0
            ? BlurParameters.y
            : ceil(sigma * 3.0);
    }

    int radius = (int)clamp(ceil(requestedRadius), 0.0, 32.0);
    float inverseVariance = 0.5 / max(sigma * sigma, 0.000001);
    float4 accumulated = DesktopTexture.Sample(LinearClampSampler, uv);
    float accumulatedWeight = 1.0;

    [loop]
    for (int tap = 1; tap <= radius; tap++)
    {
        float weight = exp(-(float)(tap * tap) * inverseVariance);
        float2 offset = texelStep * (float)tap;
        accumulated +=
            (DesktopTexture.Sample(LinearClampSampler, uv + offset) +
             DesktopTexture.Sample(LinearClampSampler, uv - offset)) * weight;
        accumulatedWeight += 2.0 * weight;
    }

    return accumulated / accumulatedWeight;
}

float4 GaussianBlurFilter(float2 uv, float2 texelStep)
{
    float requestedSigma = max(BlurParameters.x, 0.0);
    float sigma = max(requestedSigma, 0.001);
    float requestedRadius = 0.0;
    if (requestedSigma > 0.001)
    {
        requestedRadius = BlurParameters.y > 0.0
            ? BlurParameters.y
            : ceil(sigma * 3.0);
    }

    int radius = (int)clamp(ceil(requestedRadius), 0.0, 32.0);
    float inverseVariance = 0.5 / max(sigma * sigma, 0.000001);
    float4 accumulated = FilterTexture.Sample(LinearClampSampler, uv);
    float accumulatedWeight = 1.0;

    [loop]
    for (int tap = 1; tap <= radius; tap++)
    {
        float weight = exp(-(float)(tap * tap) * inverseVariance);
        float2 offset = texelStep * (float)tap;
        accumulated +=
            (FilterTexture.Sample(LinearClampSampler, uv + offset) +
             FilterTexture.Sample(LinearClampSampler, uv - offset)) * weight;
        accumulatedWeight += 2.0 * weight;
    }

    return accumulated / accumulatedWeight;
}

float4 PSBlurHorizontal(VertexOutput input) : SV_Target
{
    float2 sourceUv = DesktopUv(input.Position.xy);
    float2 texelStep = float2(1.0 / max(OutputRect.z, 1.0), 0.0);
    return GaussianBlurDesktop(sourceUv, texelStep);
}

float4 PSBlurVertical(VertexOutput input) : SV_Target
{
    float2 renderSize = max(RenderInfo.xy, 1.0.xx);
    float2 sourceUv = saturate(input.Position.xy / renderSize);
    float2 texelStep = float2(0.0, 1.0 / renderSize.y);
    return GaussianBlurFilter(sourceUv, texelStep);
}

float3 ApplyBackdropTone(float3 color)
{
    float sourceLuminance = dot(color, float3(0.2126, 0.7152, 0.0722));
    float tintLuminance = dot(BackdropTint.rgb, float3(0.2126, 0.7152, 0.0722));
    float adaptiveOpacity = tintLuminance < 0.45
        ? saturate(sourceLuminance - 0.92) * 0.06
        : saturate(0.08 - sourceLuminance) * 0.06;
    return lerp(
        color,
        BackdropTint.rgb,
        saturate(BackdropTint.a + adaptiveOpacity));
}

float4 PSBackdrop(VertexOutput input) : SV_Target
{
    float2 pixel = input.Position.xy;
    float3 color = ReadDesktop(DesktopUv(pixel));
    float vignette = saturate(length((pixel / max(RenderInfo.xy, 1.0.xx)) - 0.5) * 0.7);
    color = ApplyBackdropTone(color);
    color = lerp(color, BackdropTint.rgb, vignette * 0.006);
    return float4(color, 1.0);
}

float RoundedBoxDistance(
    float2 localPoint,
    float2 halfSize,
    float radius)
{
    float2 straightHalfSize = max(halfSize - radius, 0.0.xx);
    float2 boxCoordinates = abs(localPoint) - straightHalfSize;
    float2 outsideVector = max(boxCoordinates, 0.0.xx);
    float outsideLength = length(outsideVector);
    float insideSlab =
        min(max(boxCoordinates.x, boxCoordinates.y), 0.0);
    return outsideLength + insideSlab - radius;
}

float2 RoundedBoxOutwardNormal(
    float2 localPoint,
    float2 halfSize,
    float radius)
{
    float2 straightHalfSize = max(halfSize - radius, 0.0.xx);
    float2 boxCoordinates = abs(localPoint) - straightHalfSize;
    float2 outsideVector = max(boxCoordinates, 0.0.xx);
    float outsideLengthSquared = dot(outsideVector, outsideVector);
    float2 quadrantSign = float2(
        localPoint.x < 0.0 ? -1.0 : 1.0,
        localPoint.y < 0.0 ? -1.0 : 1.0);
    if (outsideLengthSquared > 0.000001)
    {
        return quadrantSign *
            outsideVector * rsqrt(outsideLengthSquared);
    }

    return boxCoordinates.x > boxCoordinates.y
        ? float2(quadrantSign.x, 0.0)
        : float2(0.0, quadrantSign.y);
}

float2 SafeNormalize(float2 value)
{
    float lengthSquared = dot(value, value);
    if (lengthSquared > 0.000001)
    {
        return value * rsqrt(lengthSquared);
    }

    return 0.0.xx;
}

float2 NormalizeOr(float2 value, float2 fallback)
{
    float2 normalized = SafeNormalize(value);
    if (dot(normalized, normalized) > 0.5)
    {
        return normalized;
    }

    float2 normalizedFallback = SafeNormalize(fallback);
    return dot(normalizedFallback, normalizedFallback) > 0.5
        ? normalizedFallback
        : float2(0.0, -1.0);
}

float ControlledSphereSlope(float normalizedRadius)
{
    // A spherical cap has slope r/sqrt(R^2-r^2). Using a curvature below
    // one keeps the edge finite, and the normalization preserves [0, 1].
    const float curvature = 0.64;
    float radius = saturate(normalizedRadius);
    float denominator =
        sqrt(max(1.0 - curvature * radius * radius, 0.0001));
    return radius * sqrt(1.0 - curvature) / denominator;
}

float3 ReadLensBackdrop(float2 renderPixel)
{
    float3 source = 0.0.xxx;
    [branch]
    if (SurfaceInteraction.w > 0.5)
    {
        float2 renderSize = max(RenderInfo.xy, 1.0.xx);
        source =
            FilterTexture.Sample(
                LinearClampSampler,
                saturate(renderPixel / renderSize)).rgb;
    }
    else
    {
        source =
            DesktopTexture.Sample(
                LinearClampSampler,
                DesktopUv(renderPixel)).rgb;
    }

    return DecodeCapturedColor(source);
}

struct LensSampling
{
    float2 BasePixel;
    float2 DispersionVector;
    float EdgeFactor;
};

LensSampling ResolveLensSampling(
    float2 pixel,
    float2 localPoint,
    float2 halfSize,
    float radius,
    float signedDistance)
{
    LensSampling result;
    result.BasePixel = pixel;
    result.DispersionVector = 0.0.xx;
    result.EdgeFactor = 0.0;

    float refractionHeight = SurfaceOptics.y;
    float refractionAmount = SurfaceOptics.z;
    float interiorDepth = -min(signedDistance, 0.0);
    if (refractionHeight > 0.0001 &&
        refractionAmount > 0.0001 &&
        interiorDepth < refractionHeight)
    {
        result.EdgeFactor =
            saturate(1.0 - interiorDepth / refractionHeight);
        float sphereSlope =
            ControlledSphereSlope(result.EdgeFactor);
        float displacementAmount =
            sphereSlope *
            refractionAmount *
            lerp(1.0, 0.88, saturate(SurfaceInteraction.x));

        float normalRadius =
            min(radius * 1.35, min(halfSize.x, halfSize.y));
        float2 boundaryNormal =
            RoundedBoxOutwardNormal(
                localPoint,
                halfSize,
                normalRadius);
        float2 radialNormal = SafeNormalize(localPoint);
        float normalBlend =
            saturate(SurfaceInteraction.z) * 0.28;
        float2 surfaceNormal =
            NormalizeOr(
                lerp(boundaryNormal, radialNormal, normalBlend),
                boundaryNormal);

        float2 refractiveOffset =
            -displacementAmount * surfaceNormal;
        result.BasePixel = pixel + refractiveOffset;

        float dispersionPixels =
            max(SurfaceOptics.w, 0.0) *
            sphereSlope *
            (0.32 + refractionAmount * 0.035);
        result.DispersionVector =
            surfaceNormal * dispersionPixels;
    }

    return result;
}

float3 ReadRgbSeparatedLens(
    float2 basePixel,
    float2 dispersionVector)
{
    float3 separatedColor =
        ReadLensBackdrop(basePixel);
    if (dot(dispersionVector, dispersionVector) > 0.000001)
    {
        float3 redSample =
            ReadLensBackdrop(
                basePixel - dispersionVector * 0.78);
        float3 greenSample =
            ReadLensBackdrop(basePixel);
        float3 blueSample =
            ReadLensBackdrop(
                basePixel + dispersionVector);
        separatedColor = float3(
            redSample.r,
            greenSample.g,
            blueSample.b);
    }

    return separatedColor;
}

float SelectCornerRadius(float2 localPoint, float2 halfSize)
{
    float4 radii = max(SurfaceCornerRadii, 0.0.xxxx);
    float maximumRadius =
        max(max(radii.x, radii.y), max(radii.z, radii.w));
    if (maximumRadius <= 0.0001)
    {
        radii = max(SurfaceOptics.x, 0.0).xxxx;
    }

    float radius;
    if (localPoint.y < 0.0)
    {
        radius = localPoint.x < 0.0 ? radii.x : radii.y;
    }
    else
    {
        radius = localPoint.x < 0.0 ? radii.w : radii.z;
    }

    return min(radius, min(halfSize.x, halfSize.y));
}

float4 PSLiquidGlass(VertexOutput input) : SV_Target
{
    float2 pixel = input.Position.xy;
    float2 halfSize = SurfaceBounds.zw * 0.5;
    float2 local = pixel - SurfaceBounds.xy - halfSize;
    float radius = SelectCornerRadius(local, halfSize);
    float distanceToSurface =
        RoundedBoxDistance(local, halfSize, radius);

    float shadowDistance = max(distanceToSurface, 0.0);
    float shadow = exp2(-shadowDistance * 0.18) * SurfaceAppearance.w;
    float inside = saturate(0.75 - distanceToSurface);
    if (inside <= 0.0 && shadow < 0.002)
    {
        discard;
    }

    float2 normal =
        NormalizeOr(
            RoundedBoxOutwardNormal(
                local,
                halfSize,
                radius),
            local);
    LensSampling lens =
        ResolveLensSampling(
            pixel,
            local,
            halfSize,
            radius,
            distanceToSurface);
    float edgeDepth = lens.EdgeFactor;
    float convexity = ControlledSphereSlope(edgeDepth);
    float3 refracted =
        ReadRgbSeparatedLens(
            lens.BasePixel,
            lens.DispersionVector);
    refracted = ApplyBackdropTone(refracted);

    float2 pointerDelta = (pixel - PointerInfo.xy) / max(float2(220.0, 160.0), 1.0.xx);
    float pointerGlint = exp(-dot(pointerDelta, pointerDelta) * 3.0);
    float directionalGlint = pow(saturate(dot(normalize(float2(-0.58, -0.82)), normal)), 10.0);
    float fresnel = pow(saturate(edgeDepth), 5.0);
    float topLight = saturate(1.0 - (local.y / max(halfSize.y, 1.0) + 1.0) * 0.5);
    float highlight = (fresnel * (0.36 + directionalGlint * 0.9) +
                       pointerGlint * 0.13 +
                       topLight * fresnel * 0.22) * SurfaceAppearance.z;

    float lowerInnerShadow = fresnel * saturate(dot(normal, float2(0.35, 0.94))) *
                             SurfaceAppearance.w * 0.75;
    float tintLuminance = dot(BackdropTint.rgb, float3(0.2126, 0.7152, 0.0722));
    float3 tint = tintLuminance < 0.45
        ? lerp(BackdropTint.rgb, float3(0.72, 0.9, 0.96), 0.16)
        : float3(0.9, 0.98, 1.0);
    float tintOpacity = SurfaceAppearance.y * (0.55 + convexity * 0.65);
    float3 color = lerp(refracted, tint, tintOpacity);
    color += highlight.xxx;
    color *= 1.0 - lowerInnerShadow;

    // A subtle caustic band makes the border read as physical thickness.
    float caustic = smoothstep(0.32, 0.9, edgeDepth) *
                    (1.0 - smoothstep(0.9, 1.0, edgeDepth)) *
                    SurfaceAppearance.z;
    color += float3(0.08, 0.22, 0.28) * caustic;

    if (inside <= 0.0)
    {
        return float4(float3(0.01, 0.025, 0.045), shadow * 0.72);
    }

    // Preserve the refracted source at full strength. Alpha is only the
    // rounded-edge antialiasing coverage; lowering interior alpha here would
    // blend the unfiltered backdrop back over the optical result.
    return float4(color, saturate(inside));
}
