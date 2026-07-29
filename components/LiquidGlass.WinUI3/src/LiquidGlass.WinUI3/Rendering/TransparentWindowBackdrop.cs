// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 原始实时宿主背板
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Rendering/TransparentWindowBackdrop.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT 10.0.29634.0 x64；.NET SDK 10.0.202；MSBuild 18.3.3.18118；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：使用公开 DWM alpha 与 HostBackdrop 建立未经整窗滤镜处理、可截图的实时背景，并在异步释放时恢复窗口所有权。

using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Windows.UI.Composition;
using WinRT;

namespace LiquidGlass.WinUI3.Rendering;

internal sealed class TransparentWindowBackdrop : IAsyncDisposable
{
    private readonly nint _windowHandle;
    private readonly Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop _target;
    private readonly SystemCompositionDispatcherQueueLease _dispatcherQueueLease;
    private readonly Compositor _backdropCompositor;
    private readonly CompositionBackdropBrush _hostBackdropBrush;
    private long _lastMaterialDiagnosticTick;
    private bool _disposed;

    private TransparentWindowBackdrop(
        Window window,
        SystemCompositionDispatcherQueueLease dispatcherQueueLease,
        LiquidGlassOptions options)
    {
        ArgumentNullException.ThrowIfNull(window);

        _ = options.Normalize();
        _dispatcherQueueLease = dispatcherQueueLease;
        _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (_windowHandle == 0)
        {
            throw new InvalidOperationException(
                "The WinUI window does not have an HWND.");
        }

        _target = window.As<
            Microsoft.UI.Composition.ICompositionSupportsSystemBackdrop>();
        if (_target.SystemBackdrop is not null)
        {
            throw new InvalidOperationException(
                "The window already owns a system backdrop.");
        }

        int result = NativeMethods.SetWindowAlphaComposition(
            _windowHandle,
            true);
        Marshal.ThrowExceptionForHR(result);

        Compositor? compositor = null;
        CompositionBackdropBrush? hostBackdropBrush = null;
        try
        {
            compositor = new Compositor();
            hostBackdropBrush = compositor.CreateHostBackdropBrush();
            _target.SystemBackdrop = hostBackdropBrush;
        }
        catch
        {
            hostBackdropBrush?.Dispose();
            compositor?.Dispose();
            NativeMethods.SetWindowAlphaComposition(
                _windowHandle,
                false);
            throw;
        }

        _backdropCompositor = compositor;
        _hostBackdropBrush = hostBackdropBrush;
        LiquidGlassDiagnostics.Write(
            "Window.TransparentBackdrop",
            "已直接附加原始 HostBackdrop；局部 Gaussian Blur、透明染色和边缘光由注册表面直接合成，未使用 Acrylic、Mica、VisualSurface 回读或 RGB 通道位移。");
    }

    public static async Task<TransparentWindowBackdrop> CreateAsync(
        Window window,
        LiquidGlassOptions options)
    {
        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(options);

        SystemCompositionDispatcherQueueLease dispatcherQueueLease =
            SystemCompositionDispatcherQueueLease.Acquire();
        try
        {
            return new TransparentWindowBackdrop(
                window,
                dispatcherQueueLease,
                options);
        }
        catch
        {
            await dispatcherQueueLease.DisposeAsync();
            throw;
        }
    }

    public void UpdateOptions(LiquidGlassOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(options);

        _ = options.Normalize();

        long now = Environment.TickCount64;
        if (now - _lastMaterialDiagnosticTick >= 250)
        {
            _lastMaterialDiagnosticTick = now;
            LiquidGlassDiagnostics.Write(
                "Window.Material.Update",
                "窗口继续使用未加工的实时 HostBackdrop；材质参数由局部 Composition 表面消费。");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        List<Exception> cleanupFailures = [];
        bool windowAlive =
            NativeMethods.IsWindowAlive(_windowHandle);
        if (windowAlive)
        {
            try
            {
                _target.SystemBackdrop = null;
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
                LiquidGlassDiagnostics.Write(
                    "Window.TransparentBackdrop",
                    "窗口仍有效但无法清除 SystemBackdrop；继续释放其余 Composition 资源。",
                    exception);
            }
        }

        CaptureCleanupFailure(
            cleanupFailures,
            _hostBackdropBrush.Dispose);
        CaptureCleanupFailure(
            cleanupFailures,
            _backdropCompositor.Dispose);
        if (windowAlive)
        {
            try
            {
                int result =
                    NativeMethods.SetWindowAlphaComposition(
                        _windowHandle,
                        false);
                if (result < 0)
                {
                    cleanupFailures.Add(
                        Marshal.GetExceptionForHR(result) ??
                        new InvalidOperationException(
                            $"DWM alpha restore failed with HRESULT 0x{result:X8}."));
                    LiquidGlassDiagnostics.Write(
                        "Window.TransparentBackdrop",
                        $"恢复 DWM alpha 状态失败；HRESULT=0x{result:X8}。");
                }
            }
            catch (Exception exception)
            {
                cleanupFailures.Add(exception);
                LiquidGlassDiagnostics.Write(
                    "Window.TransparentBackdrop",
                    "恢复 DWM alpha 状态时发生错误。",
                    exception);
            }
        }
        else
        {
            LiquidGlassDiagnostics.Write(
                "Window.TransparentBackdrop",
                "宿主 HWND 已销毁；其 DWM alpha 状态随窗口一同释放。");
        }

        try
        {
            await _dispatcherQueueLease.DisposeAsync();
        }
        catch (Exception exception)
        {
            cleanupFailures.Add(exception);
            LiquidGlassDiagnostics.Write(
                "Window.DispatcherQueue",
                "关闭系统 Composition DispatcherQueue 时发生错误。",
                exception);
        }

        if (cleanupFailures.Count > 0)
        {
            throw new AggregateException(
                "The transparent Window backdrop released all reachable resources, but one or more cleanup operations failed.",
                cleanupFailures);
        }
    }

    private static void CaptureCleanupFailure(
        List<Exception> failures,
        Action cleanup)
    {
        try
        {
            cleanup();
        }
        catch (Exception exception)
        {
            failures.Add(exception);
            LiquidGlassDiagnostics.Write(
                "Window.TransparentBackdrop",
                "释放 Composition 对象时发生错误；继续清理剩余资源。",
                exception);
        }
    }
}
