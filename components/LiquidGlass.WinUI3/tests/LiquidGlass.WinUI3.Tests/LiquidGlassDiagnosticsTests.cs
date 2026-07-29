// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 诊断隐私与并发契约测试
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.Tests/LiquidGlassDiagnosticsTests.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT（Build 29634）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：验证诊断默认关闭、显式订阅、敏感字段清理、异常隔离与跨线程事件交付。

using System.Collections.Concurrent;
using System.Reflection;

namespace LiquidGlass.WinUI3.Tests;

public sealed class LiquidGlassDiagnosticsTests : IDisposable
{
    private static readonly MethodInfo WriteMethod =
        typeof(LiquidGlassDiagnostics).GetMethod(
            "Write",
            BindingFlags.NonPublic | BindingFlags.Static) ??
        throw new InvalidOperationException(
            "LiquidGlassDiagnostics.Write was not found.");

    public LiquidGlassDiagnosticsTests()
    {
        LiquidGlassDiagnostics.Disable();
    }

    public void Dispose()
    {
        LiquidGlassDiagnostics.Disable();
    }

    [Fact]
    public void DiagnosticsAreOffUntilTheApplicationOptsIn()
    {
        Assert.Equal(
            LiquidGlassDiagnosticLevel.Off,
            LiquidGlassDiagnostics.Level);

        Emit("Test.Default", "No sink should receive this event.");

        Assert.Equal(
            LiquidGlassDiagnosticLevel.Off,
            LiquidGlassDiagnostics.Level);
    }

    [Fact]
    public void DiagnosticLevelValuesAreStable()
    {
        Assert.Equal(
            0,
            (int)LiquidGlassDiagnosticLevel.Off);
        Assert.Equal(
            1,
            (int)LiquidGlassDiagnosticLevel.Error);
        Assert.Equal(
            2,
            (int)LiquidGlassDiagnosticLevel.Information);
    }

    [Fact]
    public void ConfigureRejectsUndefinedLevels()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => LiquidGlassDiagnostics.Configure(
                (LiquidGlassDiagnosticLevel)99,
                _ => { }));
    }

    [Fact]
    public void OffConfigurationReleasesTheSink()
    {
        int eventCount = 0;
        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Information,
            _ => Interlocked.Increment(ref eventCount));
        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Off,
            _ => Interlocked.Increment(ref eventCount));

        Emit("Test.Disabled", "This event is disabled.");

        Assert.Equal(0, Volatile.Read(ref eventCount));
        Assert.Equal(
            LiquidGlassDiagnosticLevel.Off,
            LiquidGlassDiagnostics.Level);
    }

    [Fact]
    public void InformationSinkReceivesPrivacyFilteredEvents()
    {
        LiquidGlassDiagnosticEvent? observed = null;
        string userProfile = Environment.GetFolderPath(
            Environment.SpecialFolder.UserProfile);
        string message =
            $"Adapter=Private GPU，Display=Private Monitor；" +
            $"source='{Path.Combine(userProfile, "private", "shader.hlsl")}'";
        var failure = new IOException(
            @"Could not open D:\private-work\capture.bin");

        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Information,
            diagnosticEvent => observed = diagnosticEvent);

        Emit(
            "Renderer\r\n.Private",
            message,
            failure);

        Assert.NotNull(observed);
        Assert.Equal(
            LiquidGlassDiagnosticLevel.Error,
            observed.Level);
        Assert.Equal("Renderer .Private", observed.Area);
        Assert.DoesNotContain(
            userProfile,
            observed.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "Private GPU",
            observed.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "Private Monitor",
            observed.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            @"D:\private-work",
            observed.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "pid=",
            observed.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "tid=",
            observed.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\r', observed.Message);
        Assert.DoesNotContain('\n', observed.Message);
        Assert.Equal(nameof(IOException), observed.ExceptionType);
        Assert.Equal(failure.HResult, observed.ErrorCode);
        Assert.Equal(TimeSpan.Zero, observed.Timestamp.Offset);
    }

    [Fact]
    public void ErrorLevelSuppressesInformationalEvents()
    {
        var events = new List<LiquidGlassDiagnosticEvent>();
        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Error,
            events.Add);

        Emit("Test.Information", "Informational event.");
        Emit(
            "Test.Error",
            "Failure event.",
            new InvalidOperationException("Expected."));

        LiquidGlassDiagnosticEvent diagnosticEvent =
            Assert.Single(events);
        Assert.Equal(
            LiquidGlassDiagnosticLevel.Error,
            diagnosticEvent.Level);
    }

    [Fact]
    public void SinkFailuresNeverEscapeTheRendererCall()
    {
        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Information,
            _ => throw new InvalidOperationException(
                "The application sink failed."));

        Exception? invocationFailure = Record.Exception(
            () => Emit("Test.Sink", "The component keeps running."));

        Assert.Null(invocationFailure);
    }

    [Fact]
    public async Task ConfiguredSinkCanReceiveConcurrentRendererEvents()
    {
        var events =
            new ConcurrentQueue<LiquidGlassDiagnosticEvent>();
        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Information,
            events.Enqueue);

        Task[] producers = Enumerable.Range(0, 8)
            .Select(
                producer => Task.Run(
                    () =>
                    {
                        for (int eventIndex = 0;
                             eventIndex < 64;
                             eventIndex++)
                        {
                            Emit(
                                "Test.Concurrent",
                                $"producer={producer};event={eventIndex}");
                        }
                    }))
            .ToArray();

        await Task.WhenAll(producers);

        Assert.Equal(8 * 64, events.Count);
        Assert.All(
            events,
            diagnosticEvent => Assert.Equal(
                LiquidGlassDiagnosticLevel.Information,
                diagnosticEvent.Level));
    }

    private static void Emit(
        string area,
        string message,
        Exception? exception = null)
    {
        WriteMethod.Invoke(
            null,
            [area, message, exception]);
    }
}
