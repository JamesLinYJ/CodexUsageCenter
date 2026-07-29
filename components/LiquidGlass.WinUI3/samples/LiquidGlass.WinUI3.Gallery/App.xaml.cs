// +-------------------------------------------------------------------------
//
//   LiquidGlass.WinUI3 Gallery - 示例生命周期与显式诊断
//
//   文件:       components/LiquidGlass.WinUI3/samples/LiquidGlass.WinUI3.Gallery/App.xaml.cs
//
//   日期:       2026年07月29日
//   环境:       Microsoft Windows NT（Build 29634）x86_64；.NET SDK 10.0.202；MSBuild 18.3.3；Visual Studio Build Tools 18.5.11709.299；Windows App SDK 2.3.1
//   作者:       JamesLinYJ
//   协助:       Codex：GPT-5.6 Sol
// --------------------------------------------------------------------------

// 模块职责：创建并持有 Gallery 主窗口，并仅在开发者显式请求时把已清理的组件诊断写入应用自有日志。

using System.Text;
using Microsoft.UI.Xaml;

namespace LiquidGlass.WinUI3.Gallery;

public partial class App : Application
{
    private static readonly object DiagnosticLogGate = new();
    private Window? _window;

    public App()
    {
        InitializeComponent();
    }

    protected override void OnLaunched(
        LaunchActivatedEventArgs args)
    {
        ConfigureDevelopmentDiagnostics();
        _window = new MainWindow();
        _window.Activate();
    }

    private static void ConfigureDevelopmentDiagnostics()
    {
        string? requestedLevel = Environment.GetEnvironmentVariable(
            "LIQUIDGLASS_GALLERY_DIAGNOSTICS");
        LiquidGlassDiagnosticLevel level =
            requestedLevel?.Trim().ToUpperInvariant() switch
            {
                "ERROR" => LiquidGlassDiagnosticLevel.Error,
                "INFORMATION" => LiquidGlassDiagnosticLevel.Information,
                _ => LiquidGlassDiagnosticLevel.Off
            };
        if (level == LiquidGlassDiagnosticLevel.Off)
        {
            return;
        }

        string directory = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "LiquidGlass.WinUI3.Gallery");
        string logPath = Path.Combine(
            directory,
            "diagnostics.log");
        try
        {
            Directory.CreateDirectory(directory);
            LiquidGlassDiagnostics.Configure(
                level,
                diagnosticEvent =>
                {
                    string exception =
                        diagnosticEvent.ExceptionType is null
                            ? string.Empty
                            : $" exception={diagnosticEvent.ExceptionType}" +
                              $" error=0x{diagnosticEvent.ErrorCode:X8}";
                    string line =
                        $"{diagnosticEvent.Timestamp:O} " +
                        $"[{diagnosticEvent.Level}] " +
                        $"[{diagnosticEvent.Area}] " +
                        diagnosticEvent.Message +
                        exception +
                        Environment.NewLine;
                    lock (DiagnosticLogGate)
                    {
                        File.AppendAllText(
                            logPath,
                            line,
                            Encoding.UTF8);
                    }
                });
        }
        catch
        {
            // The Gallery remains usable when its optional development log
            // cannot be initialized.
        }
    }
}
