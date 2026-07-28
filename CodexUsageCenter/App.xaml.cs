using CodexUsageCenter.Application;
using CodexUsageCenter.Infrastructure.ExchangeRates;
using CodexUsageCenter.Infrastructure.Importing;
using CodexUsageCenter.Infrastructure.Persistence;
using CodexUsageCenter.Infrastructure.Pricing;
using CodexUsageCenter.Infrastructure.Settings;
using CodexUsageCenter.ViewModels;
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
        double glassIntensity)
    {
        if (_current?._window is MainWindow window)
        {
            window.ApplyAppearance(theme, glassIntensity);
        }
    }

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
            var message =
                $"{DateTimeOffset.UtcNow:O} {error.GetType().Name}: {error.Message}{Environment.NewLine}";
            await File.AppendAllTextAsync(
                Path.Combine(_localDataPath, "diagnostics.log"),
                message);
        }
        catch
        {
            // Diagnostics must never prevent the application from opening or closing.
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
