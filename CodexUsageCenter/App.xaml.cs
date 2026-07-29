using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Infrastructure.ExchangeRates;
using CodexUsageCenter.Infrastructure.Importing;
using CodexUsageCenter.Infrastructure.Persistence;
using CodexUsageCenter.Infrastructure.Pricing;
using CodexUsageCenter.Infrastructure.Settings;
using CodexUsageCenter.ViewModels;
using LiquidGlass.WinUI3;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.UI.Xaml;

namespace CodexUsageCenter;

/// <summary>
/// Application composition root and lifetime coordinator.
/// </summary>
public partial class App : Microsoft.UI.Xaml.Application
{
    private static App? _current;

    private readonly CancellationTokenSource _lifetimeCancellation = new();
    private readonly object _diagnosticGate = new();
    private readonly IHost _host;
    private readonly string _localDataPath;
    private Window? _window;
    private Task? _backgroundStartup;
    private int _isStopping;

    public App()
    {
        InitializeComponent();

        _current = this;
        _localDataPath = ResolveLocalDataPath();
        Directory.CreateDirectory(_localDataPath);
        UnhandledException += OnXamlUnhandledException;
        AppDomain.CurrentDomain.UnhandledException +=
            OnDomainUnhandledException;
        LiquidGlassDiagnostics.Configure(
            LiquidGlassDiagnosticLevel.Information,
            OnLiquidGlassDiagnostic);
        _host = BuildHost(_localDataPath);
    }

    public static T GetService<T>()
        where T : notnull
    {
        var app = _current ??
                  throw new InvalidOperationException("The application has not started.");
        return app._host.Services.GetRequiredService<T>();
    }

    public static Task StopHostAsync() =>
        _current?.StopAsync() ?? Task.CompletedTask;

    public static void ApplyWindowAppearance(
        ElementTheme theme,
        double glassIntensity,
        LiquidGlassPreferences? liquidGlassPreferences = null)
    {
        if (_current?._window is MainWindow window)
        {
            window.ApplyAppearance(
                theme,
                glassIntensity,
                liquidGlassPreferences);
        }
    }

    internal static MainWindow? GetMainWindow() =>
        _current?._window as MainWindow;

    internal static void WriteLifecycleDiagnostic(
        string area,
        string message) =>
        _current?.AppendDiagnostic(
            area,
            "Lifecycle",
            null,
            message,
            null);

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            await _host.StartAsync(_lifetimeCancellation.Token);

            // Creating the schema is intentionally completed before pages query it.
            // The potentially large JSONL scan starts only after the window is visible.
            await GetService<IUsageRepository>()
                .InitializeAsync(_lifetimeCancellation.Token);
        }
        catch (Exception error)
        {
            await WriteStartupDiagnosticAsync(error);
        }

        _window = new MainWindow();
        _window.Activate();

        _backgroundStartup = InitializeUsagePipelineAsync(
            _lifetimeCancellation.Token);
    }

    private static IHost BuildHost(string localDataPath)
    {
        var builder = Host.CreateApplicationBuilder();

        var databasePath = Path.Combine(localDataPath, "usage.db");
        var settingsPath = Path.Combine(localDataPath, "settings.json");
        var priceBookPath = Path.Combine(localDataPath, "model-prices.json");
        var modelsDevPriceCachePath =
            Path.Combine(localDataPath, "models-dev-prices-cache.json");
        var exchangeRateCachePath = Path.Combine(localDataPath, "ecb-rates.json");

        var settingsService = new JsonSettingsService(settingsPath);
        var initialSettings = settingsService
            .LoadAsync()
            .GetAwaiter()
            .GetResult();

        builder.Services.AddSingleton<ISettingsService>(_ => settingsService);

        builder.Services.AddSingleton<IPricingService>(
            _ => new PricingService(
                priceBookPath,
                modelsDevPriceCachePath));
        builder.Services.AddSingleton<IExchangeRateService>(
            _ => new EcbExchangeRateService(cachePath: exchangeRateCachePath));
        builder.Services.AddSingleton<IUsageChangeNotifier, UsageChangeNotifier>();

        builder.Services.AddSingleton(
            new SQLiteUsageRepository(databasePath));
        builder.Services.AddSingleton<IUsageRepository>(
            static services =>
                services.GetRequiredService<SQLiteUsageRepository>());
        builder.Services.AddSingleton<ICodexUsageImporter>(
            services => new CodexUsageImporter(
                services.GetRequiredService<SQLiteUsageRepository>(),
                initialSettings.CodexDataPath,
                services.GetRequiredService<IUsageChangeNotifier>()));

        builder.Services.AddSingleton<IDashboardService, DashboardService>();

        builder.Services.AddTransient<OverviewViewModel>();
        builder.Services.AddTransient<RequestStatsViewModel>();
        builder.Services.AddTransient<TokensViewModel>();
        builder.Services.AddTransient<SettingsViewModel>();

        return builder.Build();
    }

    private async Task InitializeUsagePipelineAsync(CancellationToken cancellationToken)
    {
        try
        {
            var settings = await GetService<ISettingsService>()
                .LoadAsync(cancellationToken);
            _ = await GetService<IPricingService>()
                .GetPricesAsync(cancellationToken);

            var repository = GetService<IUsageRepository>();
            IReadOnlyList<string> detectedModels =
                await repository.GetDetectedModelsAsync(cancellationToken);
            bool pricingSyncAttempted = detectedModels.Count > 0;
            if (pricingSyncAttempted)
            {
                await TrySyncModelsDevPricingAsync(
                    detectedModels,
                    cancellationToken);
            }

            var importer = GetService<ICodexUsageImporter>();
            await importer.ScanAsync(cancellationToken: cancellationToken);

            if (!pricingSyncAttempted)
            {
                detectedModels =
                    await repository.GetDetectedModelsAsync(cancellationToken);
                await TrySyncModelsDevPricingAsync(
                    detectedModels,
                    cancellationToken);
            }

            if (settings.AutoSync)
            {
                await importer.StartWatchingAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            await WriteStartupDiagnosticAsync(error);
        }
    }

    private async Task TrySyncModelsDevPricingAsync(
        IReadOnlyCollection<string> detectedModels,
        CancellationToken cancellationToken)
    {
        try
        {
            ModelsDevPricingSyncResult priceSync =
                await GetService<IPricingService>()
                    .SyncModelsDevPricesAsync(
                        detectedModels,
                        cancellationToken);
            _ = priceSync;
        }
        catch (OperationCanceledException) when (
            cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            // Pricing availability must not prevent the local importer and
            // file watcher from continuing to operate.
            await WriteStartupDiagnosticAsync(error);
        }
    }

    private async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _isStopping, 1) != 0)
        {
            return;
        }

        _lifetimeCancellation.Cancel();

        try
        {
            var importer = GetService<ICodexUsageImporter>();
            await importer.StopWatchingAsync(CancellationToken.None);

            if (_backgroundStartup is not null)
            {
                try
                {
                    await _backgroundStartup.WaitAsync(TimeSpan.FromSeconds(5));
                }
                catch (OperationCanceledException)
                {
                }
                catch (TimeoutException)
                {
                }
            }

            await _host.StopAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception error)
        {
            await WriteStartupDiagnosticAsync(error);
        }
        finally
        {
            LiquidGlassDiagnostics.Disable();
            UnhandledException -= OnXamlUnhandledException;
            AppDomain.CurrentDomain.UnhandledException -=
                OnDomainUnhandledException;
            if (_host is IAsyncDisposable asyncHost)
            {
                await asyncHost.DisposeAsync();
            }
            else
            {
                _host.Dispose();
            }
            _lifetimeCancellation.Dispose();
        }
    }

    private async Task WriteStartupDiagnosticAsync(Exception error)
    {
        try
        {
            await Task.Run(
                () => AppendDiagnostic(
                    "App.Background",
                    error.GetType().Name,
                    error.HResult,
                    error.Message,
                    error.StackTrace));
        }
        catch
        {
            // Diagnostics must never prevent the application from opening or closing.
        }
    }

    private void OnXamlUnhandledException(
        object sender,
        Microsoft.UI.Xaml.UnhandledExceptionEventArgs args)
    {
        Exception error = args.Exception;
        AppendDiagnostic(
            "App.XamlUnhandledException",
            error.GetType().Name,
            error.HResult,
            error.Message,
            error.StackTrace);
    }

    private void OnDomainUnhandledException(
        object sender,
        System.UnhandledExceptionEventArgs args)
    {
        if (args.ExceptionObject is Exception error)
        {
            AppendDiagnostic(
                "App.DomainUnhandledException",
                error.GetType().Name,
                error.HResult,
                error.Message,
                error.StackTrace);
            return;
        }

        AppendDiagnostic(
            "App.DomainUnhandledException",
            args.ExceptionObject.GetType().Name,
            null,
            "A non-Exception object escaped the application domain.",
            null);
    }

    private void OnLiquidGlassDiagnostic(
        LiquidGlassDiagnosticEvent diagnostic)
    {
        AppendDiagnostic(
            $"LiquidGlass.{diagnostic.Area}",
            diagnostic.ExceptionType ??
                diagnostic.Level.ToString(),
            diagnostic.ErrorCode,
            diagnostic.Message,
            null);
    }

    private void AppendDiagnostic(
        string area,
        string eventType,
        int? errorCode,
        string message,
        string? stackTrace)
    {
        try
        {
            string line =
                $"{DateTimeOffset.UtcNow:O} [{area}] {eventType}" +
                (errorCode is null
                    ? string.Empty
                    : $" (0x{errorCode.Value:X8})") +
                $": {message.ReplaceLineEndings(" ")}" +
                (string.IsNullOrWhiteSpace(stackTrace)
                    ? string.Empty
                    : $" | {stackTrace.ReplaceLineEndings(" ")}") +
                Environment.NewLine;
            lock (_diagnosticGate)
            {
                File.AppendAllText(
                    Path.Combine(_localDataPath, "diagnostics.log"),
                    line);
            }
        }
        catch
        {
            // Diagnostics must never alter application behavior.
        }
    }

    private static string ResolveLocalDataPath()
    {
        try
        {
            return Windows.Storage.ApplicationData.Current.LocalFolder.Path;
        }
        catch
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexUsageCenter");
        }
    }

}
