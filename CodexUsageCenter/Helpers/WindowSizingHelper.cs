using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using WinRT.Interop;

namespace CodexUsageCenter.Helpers;

internal sealed class WindowSizingHelper : IDisposable
{
    private const uint WmGetMinMaxInfo = 0x0024;
    private const nuint SubclassId = 0xC0DE;

    private readonly nint _windowHandle;
    private readonly int _minimumWidthInDips;
    private readonly int _minimumHeightInDips;
    private readonly SubclassProc _subclassProc;
    private bool _disposed;

    public WindowSizingHelper(Window window, int minimumWidthInDips, int minimumHeightInDips)
    {
        _windowHandle = WindowNative.GetWindowHandle(window);
        _minimumWidthInDips = minimumWidthInDips;
        _minimumHeightInDips = minimumHeightInDips;
        _subclassProc = WindowSubclassProc;

        if (!SetWindowSubclass(_windowHandle, _subclassProc, SubclassId, 0))
        {
            throw new InvalidOperationException("Unable to install the minimum-size window handler.");
        }
    }

    public double Scale => GetDpiForWindow(_windowHandle) / 96d;

    private nint WindowSubclassProc(
        nint windowHandle,
        uint message,
        nuint wParam,
        nint lParam,
        nuint subclassId,
        nuint referenceData)
    {
        if (message == WmGetMinMaxInfo)
        {
            MinMaxInfo info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
            info.MinimumTrackSize.X = (int)Math.Ceiling(_minimumWidthInDips * Scale);
            info.MinimumTrackSize.Y = (int)Math.Ceiling(_minimumHeightInDips * Scale);
            Marshal.StructureToPtr(info, lParam, false);
        }

        return DefSubclassProc(windowHandle, message, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        RemoveWindowSubclass(_windowHandle, _subclassProc, SubclassId);
        GC.SuppressFinalize(this);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public Point Reserved;
        public Point MaximumSize;
        public Point MaximumPosition;
        public Point MinimumTrackSize;
        public Point MaximumTrackSize;
    }

    private delegate nint SubclassProc(
        nint windowHandle,
        uint message,
        nuint wParam,
        nint lParam,
        nuint subclassId,
        nuint referenceData);

    [DllImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowSubclass(
        nint windowHandle,
        SubclassProc subclassProc,
        nuint subclassId,
        nuint referenceData);

    [DllImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveWindowSubclass(
        nint windowHandle,
        SubclassProc subclassProc,
        nuint subclassId);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(
        nint windowHandle,
        uint message,
        nuint wParam,
        nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint windowHandle);
}
