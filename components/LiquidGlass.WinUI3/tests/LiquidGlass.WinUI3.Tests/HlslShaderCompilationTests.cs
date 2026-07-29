// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - HLSL 管线编译验证
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.Tests/HlslShaderCompilationTests.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：从组件程序集读取实际嵌入的着色器，并以警告即错误验证全部 D3D11 运行时入口。

using System.Reflection;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;

namespace LiquidGlass.WinUI3.Tests;

public sealed class HlslShaderCompilationTests
{
    [Theory]
    [InlineData("VSMain", "vs_5_0")]
    [InlineData("PSBackdrop", "ps_5_0")]
    [InlineData("PSBlurHorizontal", "ps_5_0")]
    [InlineData("PSBlurVertical", "ps_5_0")]
    [InlineData("PSLiquidGlass", "ps_5_0")]
    public void EmbeddedShaderEntryPointCompiles(string entryPoint, string profile)
    {
        Assembly assembly = typeof(LiquidGlassOptions).Assembly;
        using Stream stream = assembly.GetManifestResourceStream(
            "LiquidGlass.WinUI3.Shaders.LiquidGlass.hlsl") ??
            throw new InvalidOperationException("找不到嵌入的 LiquidGlass.hlsl。");
        using StreamReader reader = new(stream);
        char[] source = reader.ReadToEnd().ToCharArray();
        for (int index = 0; index < source.Length; index++)
        {
            if (source[index] > 0x7f)
            {
                source[index] = ' ';
            }
        }

        ReadOnlyMemory<byte> bytecode = Compiler.Compile(
            new string(source),
            entryPoint,
            "LiquidGlass.hlsl",
            profile,
            ShaderFlags.OptimizationLevel3 |
            ShaderFlags.WarningsAreErrors);

        Assert.False(bytecode.IsEmpty);
    }

    [Theory]
    [InlineData("FrameConstants", 96)]
    [InlineData("SurfaceConstants", 80)]
    [InlineData("BlurConstants", 16)]
    public void ManagedConstantBufferMatchesHlslAbi(
        string nestedTypeName,
        int expectedSize)
    {
        Assembly assembly = typeof(LiquidGlassOptions).Assembly;
        Type rendererType = assembly.GetType(
            "LiquidGlass.WinUI3.Rendering.LiquidGlassRenderer",
            throwOnError: true)!;
        Type bufferType = rendererType.GetNestedType(
            nestedTypeName,
            BindingFlags.NonPublic) ??
            throw new InvalidOperationException(
                $"找不到常量缓冲区类型 {nestedTypeName}。");

        Assert.Equal(expectedSize, Marshal.SizeOf(bufferType));
        Assert.Equal(0, expectedSize % 16);
    }
}
