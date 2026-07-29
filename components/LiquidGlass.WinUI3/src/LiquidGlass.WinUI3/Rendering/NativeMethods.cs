// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - Win32 捕获互操作边界
//
//   文件:       components/LiquidGlass.WinUI3/src/LiquidGlass.WinUI3/Rendering/NativeMethods.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：集中声明透明窗口合成和物理屏幕坐标所需的最小 Win32 接口。

using System.Runtime.InteropServices;

namespace LiquidGlass.WinUI3.Rendering;

internal static class NativeMethods
{
    private const int SmRemoteSession = 0x1000;
    private const uint DwmBbEnable = 0x00000001;

    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    [DllImport("dwmapi.dll")]
    private static extern int DwmEnableBlurBehindWindow(
        nint window,
        in DwmBlurBehind blurBehind);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out NativeRect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref NativePoint point);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);

    public static bool IsRemoteSession => GetSystemMetrics(SmRemoteSession) != 0;

    public static bool IsWindowAlive(nint window) =>
        window != 0 &&
        IsWindow(window);

    public static int SetWindowAlphaComposition(
        nint window,
        bool enabled)
    {
        DwmBlurBehind blurBehind = new()
        {
            Flags = DwmBbEnable,
            IsEnabled = enabled ? 1 : 0,
            BlurRegion = 0,
            TransitionOnMaximized = 0
        };
        return DwmEnableBlurBehindWindow(
            window,
            in blurBehind);
    }

    public static bool TryGetClientScreenRect(nint window, out NativeRect rect)
    {
        rect = default;
        if (!GetClientRect(window, out NativeRect client))
        {
            return false;
        }

        NativePoint origin = default;
        if (!ClientToScreen(window, ref origin))
        {
            return false;
        }

        rect = new NativeRect(
            origin.X,
            origin.Y,
            origin.X + client.Right - client.Left,
            origin.Y + client.Bottom - client.Top);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct NativeRect(int Left, int Top, int Right, int Bottom)
    {
        public int Width => Math.Max(0, Right - Left);

        public int Height => Math.Max(0, Bottom - Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DwmBlurBehind
    {
        public uint Flags;

        public int IsEnabled;

        public nint BlurRegion;

        public int TransitionOnMaximized;
    }
}
