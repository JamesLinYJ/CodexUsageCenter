// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 - NuGet 消费应用生命周期
//
//   文件:       components/LiquidGlass.WinUI3/tests/LiquidGlass.WinUI3.PackageConsumer/App.xaml.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT（Build 29634）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

using Microsoft.UI.Xaml;

namespace LiquidGlass.WinUI3.PackageConsumer;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        _window.Activate();
    }
}
