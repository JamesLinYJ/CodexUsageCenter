// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - 系统 Composition 调度队列租约
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Rendering/SystemCompositionDispatcherQueueLease.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：为经典 Windows.UI.Composition 在当前 UI 线程建立公开的系统 DispatcherQueue，并以线程内引用计数管理其异步关闭。

using System.Runtime.InteropServices;
using Windows.System;

namespace LiquidGlass.WinUI3.Rendering;

internal sealed class SystemCompositionDispatcherQueueLease : IAsyncDisposable
{
    [ThreadStatic]
    private static QueueState? _currentThreadState;

    private readonly QueueState? _ownedState;
    private readonly int _threadId;
    private bool _disposed;

    private SystemCompositionDispatcherQueueLease(QueueState? ownedState)
    {
        _ownedState = ownedState;
        _threadId = Environment.CurrentManagedThreadId;
    }

    public static SystemCompositionDispatcherQueueLease Acquire()
    {
        QueueState? state = _currentThreadState;
        if (state is not null)
        {
            if (state.IsShuttingDown)
            {
                throw new InvalidOperationException(
                    "The current thread's system DispatcherQueue is shutting down.");
            }

            checked
            {
                state.ReferenceCount++;
            }

            return new SystemCompositionDispatcherQueueLease(state);
        }

        if (DispatcherQueue.GetForCurrentThread() is not null)
        {
            LiquidGlassDiagnostics.Write(
                "Window.DispatcherQueue",
                "复用当前线程已有的系统 DispatcherQueue。");
            return new SystemCompositionDispatcherQueueLease(null);
        }

        DispatcherQueueOptions options = new()
        {
            Size = Marshal.SizeOf<DispatcherQueueOptions>(),
            ThreadType = DispatcherQueueThreadType.Current,
            ApartmentType = DispatcherQueueThreadApartmentType.None
        };

        int result = CreateDispatcherQueueController(
            options,
            out nint controllerPointer);
        Marshal.ThrowExceptionForHR(result);
        if (controllerPointer == 0)
        {
            throw new InvalidOperationException(
                "CreateDispatcherQueueController returned a null controller.");
        }

        DispatcherQueueController controller;
        try
        {
            controller = DispatcherQueueController.FromAbi(controllerPointer);
        }
        finally
        {
            Marshal.Release(controllerPointer);
        }

        state = new QueueState(controller);
        _currentThreadState = state;
        LiquidGlassDiagnostics.Write(
            "Window.DispatcherQueue",
            "已通过 CoreMessaging 为当前 UI 线程创建系统 DispatcherQueue。");
        return new SystemCompositionDispatcherQueueLease(state);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownedState is null)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId != _threadId)
        {
            throw new InvalidOperationException(
                "The system DispatcherQueue lease must be released on its owning thread.");
        }

        _ownedState.ReferenceCount--;
        if (_ownedState.ReferenceCount != 0)
        {
            return;
        }

        _ownedState.IsShuttingDown = true;
        await _ownedState.Controller.ShutdownQueueAsync();
        if (ReferenceEquals(_currentThreadState, _ownedState))
        {
            _currentThreadState = null;
        }

        LiquidGlassDiagnostics.Write(
            "Window.DispatcherQueue",
            "系统 DispatcherQueue 已在所属 UI 线程完成关闭。");
    }

    [DllImport(
        "CoreMessaging.dll",
        ExactSpelling = true,
        CallingConvention = CallingConvention.StdCall)]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        out nint dispatcherQueueController);

    private sealed class QueueState(DispatcherQueueController controller)
    {
        public DispatcherQueueController Controller { get; } = controller;

        public int ReferenceCount { get; set; } = 1;

        public bool IsShuttingDown { get; set; }
    }

    private enum DispatcherQueueThreadType
    {
        Dedicated = 1,
        Current = 2
    }

    private enum DispatcherQueueThreadApartmentType
    {
        None = 0,
        ApplicationSta = 1,
        Sta = 2
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int Size;

        public DispatcherQueueThreadType ThreadType;

        public DispatcherQueueThreadApartmentType ApartmentType;
    }
}
