using CodexUsageCenter.ViewModels;
using CodexUsageCenter.Helpers;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace CodexUsageCenter.Pages;

public sealed partial class SettingsPage : Page
{
    private bool _initialized;

    public SettingsPage()
    {
        ViewModel = App.GetService<SettingsViewModel>();
        InitializeComponent();

        Loaded += OnLoaded;
        SizeChanged += OnSizeChanged;
        ViewModel.ThemeChangeRequested += OnThemeChangeRequested;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
    }

    public SettingsViewModel ViewModel { get; }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await ViewModel.InitializeAsync();
        ApplyTheme(ViewModel.SelectedTheme);
        ApplyGlassOpacity(ViewModel.GlassOpacity);
        ViewModel.SetCompactLayout(ActualWidth < 900);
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

    private void OnViewModelPropertyChanged(
        object? sender,
        PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsViewModel.GlassOpacity))
        {
            ApplyGlassOpacity(ViewModel.GlassOpacity);
        }
    }

    private void ApplyTheme(string theme)
    {
        if (XamlRoot?.Content is not FrameworkElement root)
        {
            return;
        }

        root.RequestedTheme = theme switch
        {
            SettingsViewModel.LightTheme => ElementTheme.Light,
            SettingsViewModel.DarkTheme => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        App.ApplyWindowAppearance(root.RequestedTheme, ViewModel.GlassOpacity);
    }

    private void ApplyGlassOpacity(double opacity)
    {
        AppearanceHelper.ApplyGlassIntensity(opacity);
        var theme = ViewModel.SelectedTheme switch
        {
            SettingsViewModel.LightTheme => ElementTheme.Light,
            SettingsViewModel.DarkTheme => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        App.ApplyWindowAppearance(theme, opacity);
    }
}
