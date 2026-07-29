// +-------------------------------------------------------------------------
//
//   CodexUsageCenter - 主窗口与实时玻璃生命周期
//
//   文件:       CodexUsageCenter/MainWindow.xaml.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：协调原生窗口、主题、关闭流程和 LiquidGlassHost 的异步 GPU 资源生命周期。

using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Helpers;
using LiquidGlass.WinUI3;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using Windows.UI;

namespace CodexUsageCenter;

public sealed partial class MainWindow : Window
{
    private readonly WindowSizingHelper _windowSizing;
    private Task? _glassAttachTask;
    private bool _allowClose;
    private bool _closeInProgress;
    private ElementTheme _configuredTheme = ElementTheme.Default;
    private double _glassIntensity = 0.42d;
    private LiquidGlassQualityMode _glassQuality =
        LiquidGlassQualityMode.Auto;
    private int _maximumGlassFrameRate = 60;
    private bool _applyingAccessibilityState;

    public MainWindow()
    {
        InitializeComponent();

        Title = "Codex 用量中心";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        string iconPath = Path.Combine(
            AppContext.BaseDirectory,
            "Assets",
            "AppIcon.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        WindowRoot.ActualThemeChanged += OnActualThemeChanged;
        WindowRoot.Loaded += OnWindowRootLoaded;
        ConfigureLiquidGlass();
        ApplyAccessibilityState();

        _windowSizing = new WindowSizingHelper(this, 640, 600);
        ResizeAndCenter(1280, 900);

        AppWindow.Closing += OnAppWindowClosing;
        Closed += OnClosed;
        RootFrame.Navigate(typeof(MainPage));
    }

    private void ConfigureCaptionButtons()
    {
        if (AppearanceHelper.IsHighContrast)
        {
            AppWindow.TitleBar.BackgroundColor = null;
            AppWindow.TitleBar.InactiveBackgroundColor = null;
            AppWindow.TitleBar.ButtonBackgroundColor = null;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = null;
            AppWindow.TitleBar.ButtonForegroundColor = null;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = null;
            AppWindow.TitleBar.ButtonHoverBackgroundColor = null;
            AppWindow.TitleBar.ButtonHoverForegroundColor = null;
            AppWindow.TitleBar.ButtonPressedBackgroundColor = null;
            AppWindow.TitleBar.ButtonPressedForegroundColor = null;
            return;
        }

        bool isLight = WindowRoot.ActualTheme == ElementTheme.Light;
        var foreground = isLight
            ? Colors.Black
            : Colors.White;
        var inactiveForeground = isLight
            ? ColorHelper.FromArgb(150, 0, 0, 0)
            : ColorHelper.FromArgb(170, 255, 255, 255);
        var hoverBackground = isLight
            ? ColorHelper.FromArgb(24, 0, 0, 0)
            : ColorHelper.FromArgb(30, 255, 255, 255);
        var pressedBackground = isLight
            ? ColorHelper.FromArgb(40, 0, 0, 0)
            : ColorHelper.FromArgb(48, 255, 255, 255);

        AppWindow.TitleBar.BackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.InactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = inactiveForeground;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = hoverBackground;
        AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
        AppWindow.TitleBar.ButtonPressedBackgroundColor = pressedBackground;
        AppWindow.TitleBar.ButtonPressedForegroundColor = foreground;
    }

    internal LiquidGlassCaptureStatus GlassCaptureStatus =>
        GlassHost.CaptureStatus;

    internal event EventHandler<LiquidGlassCaptureStatus>?
        GlassCaptureStatusChanged
    {
        add => GlassHost.CaptureStatusChanged += value;
        remove => GlassHost.CaptureStatusChanged -= value;
    }

    internal void ApplyAppearance(
        ElementTheme theme,
        double glassIntensity,
        LiquidGlassPreferences? liquidGlassPreferences = null)
    {
        _configuredTheme = theme;
        _glassIntensity = Math.Clamp(glassIntensity, 0.18d, 0.85d);
        if (liquidGlassPreferences is not null)
        {
            _glassQuality = liquidGlassPreferences.Quality;
            _maximumGlassFrameRate = Math.Clamp(
                liquidGlassPreferences.MaximumFrameRate,
                15,
                120);
        }

        ConfigureLiquidGlass();
        ApplyAccessibilityState();
    }

    private void ConfigureLiquidGlass()
    {
        bool isLight = _configuredTheme switch
        {
            ElementTheme.Light => true,
            ElementTheme.Dark => false,
            _ => WindowRoot.ActualTheme == ElementTheme.Light
        };
        GlassHost.Options = new LiquidGlassOptions
        {
            Quality = _glassQuality switch
            {
                LiquidGlassQualityMode.High => LiquidGlassQuality.High,
                LiquidGlassQualityMode.EnergySaver =>
                    LiquidGlassQuality.EnergySaver,
                _ => LiquidGlassQuality.Auto,
            },
            MaximumFrameRate = _maximumGlassFrameRate,
            BackdropTintOpacity = isLight
                ? 0.004d + (_glassIntensity * 0.018d)
                : 0.008d + (_glassIntensity * 0.028d),
            BackdropTintColor = isLight
                ? Color.FromArgb(255, 238, 249, 252)
                : Color.FromArgb(255, 5, 20, 31)
        };
    }

    private async void OnWindowRootLoaded(object sender, RoutedEventArgs args)
    {
        WindowRoot.Loaded -= OnWindowRootLoaded;
        App.WriteLifecycleDiagnostic(
            "MainWindow.Loaded",
            $"Window root loaded; AppWindowId={AppWindow.Id.Value}.");
        try
        {
            var settings = await App.GetService<ISettingsService>().LoadAsync();
            ApplyAppearance(
                AppearanceHelper.ToElementTheme(settings.ThemeMode),
                settings.GlassOpacity,
                settings.GetEffectiveLiquidGlass());
        }
        catch
        {
            // The preconfigured Composition options remain fully usable.
        }

        if (_closeInProgress)
        {
            return;
        }

        try
        {
            _glassAttachTask = GlassHost.AttachAsync(this);
            await _glassAttachTask;
            App.WriteLifecycleDiagnostic(
                "MainWindow.GlassAttached",
                $"Renderer state={GlassHost.CaptureStatus.State}.");
        }
        catch
        {
            // LiquidGlassHost reports any renderer fault through CaptureStatus.
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        ConfigureLiquidGlass();
        ApplyAccessibilityState();
    }

    private void ApplyAccessibilityState()
    {
        if (_applyingAccessibilityState)
        {
            return;
        }

        _applyingAccessibilityState = true;
        try
        {
            bool isHighContrast = AppearanceHelper.IsHighContrast;
            ElementTheme requestedTheme = isHighContrast
                ? ElementTheme.Default
                : _configuredTheme;
            GlassHost.RequestedTheme = requestedTheme;
            WindowRoot.RequestedTheme = requestedTheme;

            ConfigureCaptionButtons();
        }
        finally
        {
            _applyingAccessibilityState = false;
        }
    }

    private void ResizeAndCenter(int widthInDips, int heightInDips)
    {
        DisplayArea displayArea = DisplayArea.GetFromWindowId(
            AppWindow.Id,
            DisplayAreaFallback.Primary);
        RectInt32 workArea = displayArea.WorkArea;

        double scale = _windowSizing.Scale;
        int width = Math.Min(
            (int)Math.Round(widthInDips * scale),
            workArea.Width);
        int height = Math.Min(
            (int)Math.Round(heightInDips * scale),
            workArea.Height);

        int x = workArea.X + Math.Max(0, (workArea.Width - width) / 2);
        int y = workArea.Y + Math.Max(0, (workArea.Height - height) / 2);
        AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
    }

    private async void OnAppWindowClosing(
        AppWindow sender,
        AppWindowClosingEventArgs args)
    {
        App.WriteLifecycleDiagnostic(
            "MainWindow.Closing",
            $"Closing requested; allowClose={_allowClose}, closeInProgress={_closeInProgress}.");
        if (_allowClose)
        {
            return;
        }

        args.Cancel = true;
        if (_closeInProgress)
        {
            return;
        }

        _closeInProgress = true;
        if (_glassAttachTask is not null)
        {
            try
            {
                await _glassAttachTask;
            }
            catch
            {
                // DisposeAsync still owns cleanup after a failed attachment.
            }
        }

        try
        {
            await GlassHost.DisposeAsync();
        }
        catch
        {
            // A renderer fault must not strand a window that the user closed.
        }

        try
        {
            await App.StopHostAsync();
        }
        catch
        {
            // Shutdown must not strand a window that the user already closed.
        }
        finally
        {
            _allowClose = true;
            AppWindow.Closing -= OnAppWindowClosing;
            Close();
        }
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        App.WriteLifecycleDiagnostic(
            "MainWindow.Closed",
            "The WinUI Window raised Closed.");
        Closed -= OnClosed;
        WindowRoot.ActualThemeChanged -= OnActualThemeChanged;
        _windowSizing.Dispose();
    }
}
