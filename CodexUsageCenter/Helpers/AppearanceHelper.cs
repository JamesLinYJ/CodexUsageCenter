using CodexUsageCenter.Domain;
using Microsoft.UI.Xaml;
using System.Runtime.InteropServices;

namespace CodexUsageCenter.Helpers;

internal static class AppearanceHelper
{
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HighContrastOn = 0x00000001;

    public static bool IsHighContrast
    {
        get
        {
            var state = new HighContrastState
            {
                Size = (uint)Marshal.SizeOf<HighContrastState>(),
            };
            return SystemParametersInfo(
                       SpiGetHighContrast,
                       state.Size,
                       ref state,
                       0) &&
                   (state.Flags & HighContrastOn) != 0;
        }
    }

    public static ElementTheme ToElementTheme(AppThemeMode themeMode) =>
        themeMode switch
        {
            AppThemeMode.Light => ElementTheme.Light,
            AppThemeMode.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct HighContrastState
    {
        public uint Size;
        public uint Flags;
        public nint DefaultScheme;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(
        uint action,
        uint parameter,
        ref HighContrastState state,
        uint updateFlags);
}
