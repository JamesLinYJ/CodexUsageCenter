using CodexUsageCenter.ViewModels;
using CodexUsageCenter.Domain;
using LiquidGlass.WinUI3;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace CodexUsageCenter.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _initialized;
    private MainWindow? _statusWindow;

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnSizeChanged;
        ViewModel.ThemeChangeRequested += OnThemeChangeRequested;
        ViewModel.GlassPreferencesChangeRequested +=
            OnGlassPreferencesChangeRequested;
    }

    public SettingsViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        SubscribeToGlassStatus();
        ViewModel.SetCompactLayout(ActualWidth < 900);
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await ViewModel.InitializeAsync();
        ApplyTheme(ViewModel.SelectedTheme);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        UnsubscribeFromGlassStatus();
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        ViewModel.SetCompactLayout(e.NewSize.Width < 900);
    }

    private async void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker
            {
                SuggestedStartLocation = PickerLocationId.DocumentsLibrary,
                ViewMode = PickerViewMode.List
            };
            picker.FileTypeFilter.Add("*");

            var windowId = XamlRoot.ContentIslandEnvironment.AppWindowId;
            var windowHandle = Microsoft.UI.Win32Interop.GetWindowFromWindowId(windowId);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, windowHandle);

            var folder = await picker.PickSingleFolderAsync();
            if (folder is not null)
            {
                ViewModel.SetCodexRootPath(folder.Path);
                LogPathBox.Focus(FocusState.Programmatic);
            }
        }
        catch (Exception ex)
        {
            ViewModel.ReportError("无法打开文件夹选择器", ex.Message);
        }
    }

    private void RemovePrice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: ModelPriceEditor price })
        {
            ViewModel.RemoveModelPrice(price);
        }
    }

    private async void RebuildIndex_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "重建本地统计索引？",
            Content = "这会清除应用的 SQLite 统计缓存并重新读取 Codex 日志。不会删除或修改 .codex 中的任何原始文件。",
            PrimaryButtonText = "重建",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.RebuildIndexAsync();
        }
    }

    private void OnThemeChangeRequested(object? sender, string theme)
    {
        ApplyTheme(theme);
    }

    private void OnGlassPreferencesChangeRequested(
        object? sender,
        EventArgs e)
    {
        ApplyWindowAppearance(
            ResolveTheme(ViewModel.SelectedTheme));
    }

    private void ApplyTheme(string theme)
    {
        if (XamlRoot?.Content is not FrameworkElement root)
        {
            return;
        }

        root.RequestedTheme = ResolveTheme(theme);
        ApplyWindowAppearance(root.RequestedTheme);
    }

    private void ApplyWindowAppearance(
        ElementTheme theme)
    {
        App.ApplyWindowAppearance(
            theme,
            ViewModel.GlassOpacity,
            BuildLiquidGlassPreferences());
    }

    private static ElementTheme ResolveTheme(string theme) =>
        theme switch
        {
            SettingsViewModel.LightTheme => ElementTheme.Light,
            SettingsViewModel.DarkTheme => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };

    private LiquidGlassPreferences BuildLiquidGlassPreferences()
    {
        LiquidGlassQualityMode quality =
            ViewModel.SelectedGlassQuality switch
            {
                SettingsViewModel.HighGlassQuality =>
                    LiquidGlassQualityMode.High,
                SettingsViewModel.EnergySaverGlassQuality =>
                    LiquidGlassQualityMode.EnergySaver,
                _ => LiquidGlassQualityMode.Auto,
            };
        return new LiquidGlassPreferences(
            quality,
            Math.Clamp(
                (int)Math.Round(ViewModel.MaximumGlassFrameRate),
                15,
                120));
    }

    private void SubscribeToGlassStatus()
    {
        MainWindow? window = App.GetMainWindow();
        if (ReferenceEquals(_statusWindow, window))
        {
            if (window is not null)
            {
                ApplyGlassStatus(window.GlassCaptureStatus);
            }

            return;
        }

        UnsubscribeFromGlassStatus();
        _statusWindow = window;
        if (_statusWindow is null)
        {
            return;
        }

        _statusWindow.GlassCaptureStatusChanged +=
            OnGlassCaptureStatusChanged;
        ApplyGlassStatus(_statusWindow.GlassCaptureStatus);
    }

    private void UnsubscribeFromGlassStatus()
    {
        if (_statusWindow is null)
        {
            return;
        }

        _statusWindow.GlassCaptureStatusChanged -=
            OnGlassCaptureStatusChanged;
        _statusWindow = null;
    }

    private void OnGlassCaptureStatusChanged(
        object? sender,
        LiquidGlassCaptureStatus status)
    {
        ApplyGlassStatus(status);
    }

    private void ApplyGlassStatus(
        LiquidGlassCaptureStatus status)
    {
        string state = status.State switch
        {
            LiquidGlassCaptureState.Starting => "正在启动",
            LiquidGlassCaptureState.Active => "实时渲染中",
            LiquidGlassCaptureState.Unavailable => "当前环境不可用",
            LiquidGlassCaptureState.Faulted => "渲染异常",
            LiquidGlassCaptureState.Disposed => "已停止",
            _ => "尚未附加",
        };

        List<string> details = [];
        if (!string.IsNullOrWhiteSpace(status.AdapterName))
        {
            details.Add(status.AdapterName);
        }

        if (!string.IsNullOrWhiteSpace(status.DisplayName))
        {
            details.Add(status.DisplayName);
        }

        if (status.FramesPerSecond > 0d)
        {
            details.Add($"{status.FramesPerSecond:0.#} FPS");
        }

        if (status.IsHdr)
        {
            details.Add("HDR");
        }

        if (!string.IsNullOrWhiteSpace(status.Message))
        {
            details.Add(status.Message);
        }

        ViewModel.UpdateLiquidGlassStatus(
            state,
            details.Count > 0
                ? string.Join(" · ", details)
                : "等待 Windows Composition 状态");
    }
}
