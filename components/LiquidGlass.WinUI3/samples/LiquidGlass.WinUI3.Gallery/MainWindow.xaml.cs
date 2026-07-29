// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 Gallery - 实时材质参数面板
//
//   文件:       components/LiquidGlass.WinUI3/samples/LiquidGlass.WinUI3.Gallery/MainWindow.xaml.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows 11 专业版 Insider Preview（Build 29617）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：把 Gallery 控件值映射到组件公开选项与材质，并展示渲染状态；不包含应用业务或私有数据。

using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.Graphics;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LiquidGlass.WinUI3.Gallery;

public sealed partial class MainWindow : Window
{
    private Color _backdropTintColor =
        LiquidGlassBackdropPresets.Balanced
            .BackdropTintColor;
    private bool _isReady;
    private ulong _materialRevision;

    public MainWindow()
    {
        InitializeComponent();
        Title = "LiquidGlass.WinUI3 Gallery";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.Resize(new SizeInt32(1180, 820));
        ConfigureCaptionButtons();

        GlassHost.CaptureStatusChanged += OnCaptureStatusChanged;
        Root.Loaded += OnRootLoaded;
        Root.ActualThemeChanged +=
            OnRootActualThemeChanged;
        Closed += OnClosed;
    }

    private async void OnRootLoaded(
        object sender,
        RoutedEventArgs args)
    {
        Root.Loaded -= OnRootLoaded;
        _isReady = true;
        ApplyWindowMaterial();
        ApplySurfaceMaterial();
        UpdateParameterReadout();
        try
        {
            await GlassHost.AttachAsync(this);
        }
        catch (Exception exception)
        {
            StatusText.Text =
                $"附加失败：{exception.Message}";
        }
    }

    private void OnTintSliderValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs args)
    {
        if (!_isReady)
        {
            return;
        }

        ApplyWindowMaterial();
        ApplySurfaceMaterial();
        UpdateParameterReadout();
    }

    private void OnSurfaceSliderValueChanged(
        object sender,
        RangeBaseValueChangedEventArgs args)
    {
        if (!_isReady)
        {
            return;
        }

        ApplySurfaceMaterial();
        UpdateParameterReadout();
    }

    private void OnQualitySelectionChanged(
        object sender,
        SelectionChangedEventArgs args)
    {
        if (!_isReady)
        {
            return;
        }

        ApplyWindowMaterial();
        UpdateParameterReadout();
    }

    private void OnFrameRateChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args)
    {
        if (!_isReady)
        {
            return;
        }

        ApplyWindowMaterial();
        UpdateParameterReadout();
    }

    private void OnBackdropPresetClick(
        object sender,
        RoutedEventArgs args)
    {
        if (!_isReady ||
            sender is not Button button)
        {
            return;
        }

        LiquidGlassOptions preset =
            button.Tag?.ToString() switch
            {
                "Clear" =>
                    LiquidGlassBackdropPresets.Clear,
                "Immersive" =>
                    LiquidGlassBackdropPresets.Immersive,
                _ =>
                    LiquidGlassBackdropPresets.Balanced
        };
        _isReady = false;
        TintSlider.Value =
            preset.BackdropTintOpacity;
        _backdropTintColor =
            preset.BackdropTintColor;
        _isReady = true;
        ApplyWindowMaterial();
        ApplySurfaceMaterial();
        UpdateParameterReadout();
    }

    private void ApplyWindowMaterial()
    {
        if (!_isReady)
        {
            return;
        }

        LiquidGlassQuality quality =
            QualitySelector.SelectedItem is ComboBoxItem item &&
            Enum.TryParse(
                item.Tag?.ToString(),
                ignoreCase: true,
                out LiquidGlassQuality parsed)
                ? parsed
                : LiquidGlassQuality.Auto;
        int frameRate = double.IsFinite(FrameRateBox.Value)
            ? (int)Math.Round(FrameRateBox.Value)
            : 60;
        GlassHost.Options = new LiquidGlassOptions
        {
            Quality = quality,
            MaximumFrameRate = frameRate,
            BackdropTintOpacity = 0d,
            BackdropTintColor =
                _backdropTintColor
        };
    }

    private void ApplySurfaceMaterial()
    {
        if (!_isReady)
        {
            return;
        }

        LiquidGlassMaterial material = new()
        {
            RefractionHeight =
                RefractionHeightSlider.Value,
            RefractionAmount = 0d,
            BlurRadius =
                SurfaceBlurSlider.Value,
            ChromaticAberration = 0d,
            TintOpacity =
                TintSlider.Value,
            HighlightOpacity =
                HighlightSlider.Value,
            ShadowOpacity =
                ShadowSlider.Value
        };
        HeroSurface.Material = material;
        PreviewCardSurface.Material = material;
        PreviewDenseSurface.Material = material;
        LiquidGlass.SetMaterial(
            PreviewOrbSurface,
            material);
        LiquidGlass.SetMaterial(
            PreviewNavigationSurface,
            material);
        LiquidGlass.SetMaterial(
            HeroCardButton,
            material);
        LiquidGlass.SetMaterial(
            HeroPillButton,
            material);
        LiquidGlass.SetMaterial(
            OverviewButton,
            material);
        LiquidGlass.SetMaterial(
            ComponentsButton,
            material);
        LiquidGlass.SetMaterial(
            ParametersButton,
            material);
    }

    private void UpdateParameterReadout()
    {
        _materialRevision = checked(
            _materialRevision + 1UL);
        TintValueText.Text =
            $"{TintSlider.Value:P0}";
        SurfaceBlurValueText.Text =
            $"{SurfaceBlurSlider.Value:0} DIP";
        RefractionHeightValueText.Text =
            $"{RefractionHeightSlider.Value:0} DIP";
        RefractionAmountValueText.Text = "—";
        ChromaValueText.Text = "—";
        HighlightValueText.Text =
            $"{HighlightSlider.Value:P0}";
        ShadowValueText.Text =
            $"{ShadowSlider.Value:P0}";
        AppliedValuesText.Text =
            $"参数版本 #{_materialRevision} · " +
            "已提交到 10 个直接背板预览表面";
    }

    private void OnCaptureStatusChanged(
        object? sender,
        LiquidGlassCaptureStatus status)
    {
        void UpdateText()
        {
            string details = string.IsNullOrWhiteSpace(
                status.Message)
                ? string.Empty
                : $" · {status.Message}";
            StatusText.Text =
                $"{status.State} · {status.AdapterName} · " +
                $"{status.DisplayName}{details}";
        }

        if (DispatcherQueue.HasThreadAccess)
        {
            UpdateText();
        }
        else
        {
            DispatcherQueue.TryEnqueue(UpdateText);
        }
    }

    private void ConfigureCaptionButtons()
    {
        Color foreground =
            Root.ActualTheme switch
            {
                ElementTheme.Dark =>
                    Colors.White,
                ElementTheme.Light =>
                    Colors.Black,
                _ =>
                    GetSystemCaptionForeground()
            };
        AppWindow.TitleBar.ButtonBackgroundColor =
            Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor =
            Colors.Transparent;
        AppWindow.TitleBar.ButtonForegroundColor =
            foreground;
        AppWindow.TitleBar.ButtonInactiveForegroundColor =
            Color.FromArgb(
                160,
                foreground.R,
                foreground.G,
                foreground.B);
    }

    private static Color GetSystemCaptionForeground()
    {
        Color background =
            new UISettings().GetColorValue(
                UIColorType.Background);
        double luminance =
            ((0.2126d * background.R) +
             (0.7152d * background.G) +
             (0.0722d * background.B)) /
            byte.MaxValue;
        return luminance >= 0.5d
            ? Colors.Black
            : Colors.White;
    }

    private void OnRootActualThemeChanged(
        FrameworkElement sender,
        object args) =>
        ConfigureCaptionButtons();

    private async void OnClosed(
        object sender,
        WindowEventArgs args)
    {
        Closed -= OnClosed;
        Root.ActualThemeChanged -=
            OnRootActualThemeChanged;
        GlassHost.CaptureStatusChanged -=
            OnCaptureStatusChanged;
        try
        {
            await GlassHost.DisposeAsync();
        }
        catch (Exception exception)
        {
            Trace.TraceError(
                "LiquidGlassHost cleanup failed: {0}",
                exception);
        }
    }
}
