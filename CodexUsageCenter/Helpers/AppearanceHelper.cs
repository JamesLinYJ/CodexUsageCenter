using CodexUsageCenter.Domain;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;

namespace CodexUsageCenter.Helpers;

internal static class AppearanceHelper
{
    private const double DefaultGlassIntensity = 0.42d;
    private const uint SpiGetHighContrast = 0x0042;
    private const uint HighContrastOn = 0x00000001;

    private static readonly string[] GlassBrushKeys =
    [
        "GlassCardBrush",
        "GlassCardDenseBrush",
        "GlassHoverBrush",
        "DockBrush",
    ];

    private static double _glassIntensity = DefaultGlassIntensity;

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

    public static void ApplyGlassIntensity(double intensity)
    {
        _glassIntensity = Math.Clamp(intensity, 0.18d, 0.85d);
        var brushOpacity = IsHighContrast
            ? 1d
            : _glassIntensity;

        foreach (var resourceKey in GlassBrushKeys)
        {
            if (Microsoft.UI.Xaml.Application.Current.Resources.TryGetValue(
                    resourceKey,
                    out var resource) &&
                resource is Brush brush)
            {
                if (brush is AcrylicBrush acrylicBrush &&
                    !IsHighContrast)
                {
                    bool isDense =
                        resourceKey == "GlassCardDenseBrush";
                    acrylicBrush.Opacity = 1d;
                    acrylicBrush.TintOpacity = isDense
                        ? 0.11d + (_glassIntensity * 0.21d)
                        : 0.07d + (_glassIntensity * 0.18d);
                    acrylicBrush.TintLuminosityOpacity = isDense
                        ? 0.22d + (_glassIntensity * 0.20d)
                        : 0.17d + (_glassIntensity * 0.20d);
                }
                else
                {
                    brush.Opacity = brushOpacity;
                }
            }
        }
    }

    public static void RefreshGlassIntensity() =>
        ApplyGlassIntensity(_glassIntensity);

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
