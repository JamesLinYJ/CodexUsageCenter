using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Helpers;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;
using WinRT;

namespace CodexUsageCenter;

public sealed partial class MainWindow : Window
{
    private readonly WindowSizingHelper _windowSizing;
    private DesktopAcrylicController? _acrylicController;
    private SystemBackdropConfiguration? _backdropConfiguration;
    private bool _allowClose;
    private bool _closeInProgress;
    private ElementTheme _configuredTheme = ElementTheme.Default;
    private double _glassIntensity = 0.42d;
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
        Activated += OnWindowActivated;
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
            AppWindow.TitleBar.ButtonBackgroundColor = null;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = null;
            AppWindow.TitleBar.ButtonForegroundColor = null;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = null;
            return;
        }

        var foreground = WindowRoot.ActualTheme == ElementTheme.Light
            ? Colors.Black
            : Colors.White;
        var inactiveForeground = WindowRoot.ActualTheme == ElementTheme.Light
            ? ColorHelper.FromArgb(150, 0, 0, 0)
            : ColorHelper.FromArgb(170, 255, 255, 255);

        AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = inactiveForeground;
    }

    internal void ApplyAppearance(ElementTheme theme, double glassIntensity)
    {
        _configuredTheme = theme;
        _glassIntensity = Math.Clamp(glassIntensity, 0.18d, 0.85d);
        ApplyAccessibilityState();
    }

    private async void OnWindowRootLoaded(object sender, RoutedEventArgs args)
    {
        WindowRoot.Loaded -= OnWindowRootLoaded;
        try
        {
            var settings = await App.GetService<ISettingsService>().LoadAsync();
            ApplyAppearance(
                AppearanceHelper.ToElementTheme(settings.ThemeMode),
                settings.GlassOpacity);
        }
        catch
        {
            // The defaults declared in XAML remain fully usable.
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        ApplyAccessibilityState();
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (_backdropConfiguration is not null)
        {
            _backdropConfiguration.IsInputActive =
                args.WindowActivationState != WindowActivationState.Deactivated;
        }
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
            WindowRoot.RequestedTheme = isHighContrast
                ? ElementTheme.Default
                : _configuredTheme;
            AmbientLayer.Visibility = isHighContrast
                ? Visibility.Collapsed
                : Visibility.Visible;

            if (isHighContrast)
            {
                DisposeAcrylicController();
            }
            else
            {
                EnsureAcrylicController();
                ConfigureAcrylicMaterial();
            }

            AppearanceHelper.ApplyGlassIntensity(_glassIntensity);
            ConfigureCaptionButtons();
        }
        finally
        {
            _applyingAccessibilityState = false;
        }
    }

    private void EnsureAcrylicController()
    {
        if (_acrylicController is not null ||
            !DesktopAcrylicController.IsSupported())
        {
            return;
        }

        SystemBackdrop = null;
        var configuration = new SystemBackdropConfiguration
        {
            IsInputActive = true,
            IsHighContrast = false,
        };
        var controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin,
        };

        controller.SetSystemBackdropConfiguration(configuration);
        if (!controller.AddSystemBackdropTarget(
                this.As<ICompositionSupportsSystemBackdrop>()))
        {
            controller.Dispose();
            return;
        }

        _backdropConfiguration = configuration;
        _acrylicController = controller;
    }

    private void ConfigureAcrylicMaterial()
    {
        if (_acrylicController is null ||
            _backdropConfiguration is null)
        {
            return;
        }

        bool isLight = WindowRoot.ActualTheme == ElementTheme.Light;
        _backdropConfiguration.Theme = isLight
            ? SystemBackdropTheme.Light
            : SystemBackdropTheme.Dark;
        _backdropConfiguration.IsHighContrast = false;

        _acrylicController.Kind = DesktopAcrylicKind.Thin;
        _acrylicController.TintColor = isLight
            ? ColorHelper.FromArgb(255, 226, 244, 246)
            : ColorHelper.FromArgb(255, 4, 19, 29);
        _acrylicController.FallbackColor = isLight
            ? ColorHelper.FromArgb(255, 216, 235, 243)
            : ColorHelper.FromArgb(255, 8, 27, 42);
        _acrylicController.TintOpacity = (float)(isLight
            ? 0.02d + (_glassIntensity * 0.08d)
            : 0.025d + (_glassIntensity * 0.09d));
        _acrylicController.LuminosityOpacity =
            (float)(0.12d + (_glassIntensity * 0.22d));
    }

    private void DisposeAcrylicController()
    {
        _acrylicController?.Dispose();
        _acrylicController = null;
        _backdropConfiguration = null;
        SystemBackdrop = null;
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
        Closed -= OnClosed;
        Activated -= OnWindowActivated;
        WindowRoot.ActualThemeChanged -= OnActualThemeChanged;
        DisposeAcrylicController();
        _windowSizing.Dispose();
    }
}
