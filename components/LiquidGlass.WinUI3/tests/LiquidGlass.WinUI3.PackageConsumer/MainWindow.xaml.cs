// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - NuGet 控件与资源消费门禁
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.PackageConsumer/MainWindow.xaml.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT（Build 29634）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

using Microsoft.UI.Xaml;

namespace LiquidGlass.WinUI3.PackageConsumer;

public sealed partial class MainWindow : Window
{
    private Task _attachTask = Task.CompletedTask;

    public MainWindow()
    {
        InitializeComponent();
        GlassHost.Loaded += OnGlassHostLoaded;
        Closed += OnClosed;
    }

    private void OnGlassHostLoaded(object sender, RoutedEventArgs args)
    {
        GlassHost.Loaded -= OnGlassHostLoaded;
        _attachTask = GlassHost.AttachAsync(this);
    }

    private async void OnClosed(object sender, WindowEventArgs args)
    {
        try
        {
            await _attachTask;
        }
        finally
        {
            await GlassHost.DisposeAsync();
        }
    }
}
