using System.Collections.ObjectModel;
using System.ComponentModel;
using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml.Controls;

namespace CodexUsageCenter.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    public const string SystemTheme = "跟随系统";
    public const string LightTheme = "浅色";
    public const string DarkTheme = "深色";
    public const string AutomaticGlassQuality = "自动";
    public const string HighGlassQuality = "高质量";
    public const string EnergySaverGlassQuality = "节能";

    private readonly ISettingsService _settingsService;
    private readonly IPricingService _pricingService;
    private readonly IExchangeRateService _exchangeRateService;
    private readonly ICodexUsageImporter _importer;
    private readonly HashSet<string> _persistedModels =
        new(StringComparer.OrdinalIgnoreCase);

    private bool _initialized;
    private bool _isInitializing;
    private bool _isCompactLayout;
    private bool _isUpdatingCurrencies;
    private bool _isPopulatingPrices;
    private bool _pricesDirty;
    public SettingsViewModel(
        ISettingsService settingsService,
        IPricingService pricingService,
        IExchangeRateService exchangeRateService,
        ICodexUsageImporter importer)
    {
        _settingsService = settingsService;
        _pricingService = pricingService;
        _exchangeRateService = exchangeRateService;
        _importer = importer;

        AvailableThemes = [SystemTheme, LightTheme, DarkTheme];
        AvailableGlassQualities =
        [
            AutomaticGlassQuality,
            HighGlassQuality,
            EnergySaverGlassQuality,
        ];
        AvailableCurrencies =
        [
            "USD", "EUR", "JPY", "BGN", "CZK", "DKK", "GBP", "HUF",
            "PLN", "RON", "SEK", "CHF", "ISK", "NOK", "TRY", "AUD",
            "BRL", "CAD", "CNY", "HKD", "IDR", "ILS", "INR", "KRW",
            "MXN", "MYR", "NZD", "PHP", "SGD", "THB", "ZAR"
        ];
        ModelPrices = [];
    }

    public event EventHandler<string>? ThemeChangeRequested;

    public event EventHandler? GlassPreferencesChangeRequested;

    public ObservableCollection<string> AvailableThemes { get; }

    public ObservableCollection<string> AvailableGlassQualities { get; }

    public ObservableCollection<string> AvailableCurrencies { get; }

    public ObservableCollection<ModelPriceEditor> ModelPrices { get; }

    [ObservableProperty]
    public partial string CodexRootPath { get; set; } =
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".codex");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsManualExchangeRate))]
    [NotifyPropertyChangedFor(nameof(CanRefreshExchangeRate))]
    public partial bool IsAutomaticExchangeRate { get; set; } = true;

    [ObservableProperty]
    public partial string SelectedCurrency { get; set; } = "USD";

    [ObservableProperty]
    public partial double ManualExchangeRateEditor { get; set; } = 1d;

    [ObservableProperty]
    public partial bool IsAutoSyncEnabled { get; set; } = true;

    [ObservableProperty]
    public partial string SelectedTheme { get; set; } = SystemTheme;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GlassOpacityText))]
    public partial double GlassOpacity { get; set; } = 0.42d;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaximumGlassFrameRateText))]
    public partial string SelectedGlassQuality { get; set; } =
        AutomaticGlassQuality;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaximumGlassFrameRateText))]
    public partial double MaximumGlassFrameRate { get; set; } = 60d;

    [ObservableProperty]
    public partial string GlassRendererState { get; set; } = "尚未附加";

    [ObservableProperty]
    public partial string GlassRendererDetail { get; set; } =
        "等待窗口实时材质初始化";

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial bool IsRefreshingExchangeRate { get; set; }

    [ObservableProperty]
    public partial bool HasScanWarning { get; set; }

    [ObservableProperty]
    public partial string SyncState { get; set; } = "正在读取状态";

    [ObservableProperty]
    public partial string IndexedEventsText { get; set; } = "—";

    [ObservableProperty]
    public partial string LastSyncText { get; set; } = "尚未同步";

    [ObservableProperty]
    public partial string DataHealthText { get; set; } = "检查中";

    [ObservableProperty]
    public partial string ScanProgressAccessibleText { get; set; } = "未开始扫描";

    [ObservableProperty]
    public partial string ExchangeRateSummary { get; set; } = "1 USD = 1 USD";

    [ObservableProperty]
    public partial string ExchangeRateUpdatedText { get; set; } = "默认显示美元";

    [ObservableProperty]
    public partial string ModelsDevSyncSummary { get; set; } = "等待本次启动同步";

    [ObservableProperty]
    public partial string ModelsDevSyncDetail { get; set; } =
        "仅为本机日志中已检测到的模型获取价格";

    [ObservableProperty]
    public partial bool IsMessageOpen { get; set; }

    [ObservableProperty]
    public partial string StatusTitle { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatusMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial InfoBarSeverity MessageSeverity { get; set; } =
        InfoBarSeverity.Informational;

    public bool IsManualExchangeRate => !IsAutomaticExchangeRate;

    public bool CanScan => !IsScanning;

    public bool CanRefreshExchangeRate =>
        IsAutomaticExchangeRate &&
        !IsRefreshingExchangeRate &&
        !string.Equals(
            NormalizeCurrency(SelectedCurrency),
            "USD",
            StringComparison.OrdinalIgnoreCase);

    public string GlassOpacityText => $"{GlassOpacity:P0}";

    public string MaximumGlassFrameRateText =>
        SelectedGlassQuality == EnergySaverGlassQuality
            ? $"{Math.Min(Math.Round(MaximumGlassFrameRate), 30d):0} FPS（节能上限）"
            : $"{Math.Round(MaximumGlassFrameRate):0} FPS";

    public async Task InitializeAsync()
    {
        if (_initialized || _isInitializing)
        {
            return;
        }

        _isInitializing = true;
        try
        {
            var settingsTask = _settingsService.LoadAsync();
            var pricesTask = _pricingService.GetPricesAsync();
            var healthTask = _importer.GetHealthAsync();
            await Task.WhenAll(settingsTask, pricesTask, healthTask);

            var settings = await settingsTask;
            CodexRootPath = settings.CodexDataPath;
            SelectedCurrency = NormalizeCurrency(settings.DisplayCurrency);
            IsAutomaticExchangeRate = IsAutomaticMode(settings.ExchangeRateMode);
            ManualExchangeRateEditor = DecimalToEditor(settings.ManualUsdRate, 1d);
            SelectedTheme = ThemeToDisplayName(settings.ThemeMode);
            GlassOpacity = Math.Clamp(settings.GlassOpacity, 0.18d, 0.85d);
            LiquidGlassPreferences liquidGlass =
                settings.GetEffectiveLiquidGlass();
            SelectedGlassQuality =
                GlassQualityToDisplayName(liquidGlass.Quality);
            MaximumGlassFrameRate = Math.Clamp(
                liquidGlass.MaximumFrameRate,
                15,
                120);
            IsAutoSyncEnabled = settings.AutoSync;

            ReplaceModelPrices(await pricesTask);
            ApplyModelsDevSync(_pricingService.LastModelsDevSync);

            ApplyHealth(await healthTask);
            await LoadExchangeRateAsync(forceRefresh: false);
            _initialized = true;
        }
        catch (Exception ex)
        {
            ReportError("设置加载失败", ex.Message);
            _initialized = true;
        }
        finally
        {
            _isInitializing = false;
        }
    }

    public async Task RefreshPricingAsync()
    {
        ApplyModelsDevSync(_pricingService.LastModelsDevSync);
        if (_pricesDirty || _isInitializing)
        {
            return;
        }

        ReplaceModelPrices(await _pricingService.GetPricesAsync());
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        try
        {
            ValidatePrices();
            var settings = BuildSettings();
            _ = await ApplyDataSettingsAsync(
                settings,
                runScan: false,
                forceRebuild: false,
                progress: null);

            var currentModels = new HashSet<string>(
                ModelPrices.Select(row => row.Model.Trim()),
                StringComparer.OrdinalIgnoreCase);
            foreach (var removedModel in _persistedModels.Except(currentModels).ToArray())
            {
                await _pricingService.DeletePriceAsync(removedModel);
            }

            foreach (var editor in ModelPrices)
            {
                await _pricingService.UpsertPriceAsync(editor.ToModelPrice());
            }

            _persistedModels.Clear();
            foreach (var model in currentModels)
            {
                _persistedModels.Add(model);
            }

            _pricesDirty = false;
            ShowMessage(
                "设置已保存",
                "模型价格变化会立即应用到全部历史估算；手动值会覆盖 models.dev。",
                InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            ReportError("无法保存设置", ex.Message);
        }
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        await RunImportAsync(rebuild: false);
    }

    public async Task RebuildIndexAsync()
    {
        if (IsScanning)
        {
            return;
        }

        await RunImportAsync(rebuild: true);
    }

    [RelayCommand]
    private async Task RefreshExchangeRateAsync()
    {
        if (!CanRefreshExchangeRate)
        {
            return;
        }

        await LoadExchangeRateAsync(forceRefresh: true);
    }

    [RelayCommand]
    private void AddModelPrice()
    {
        var suffix = 1;
        var model = "新模型";
        while (ModelPrices.Any(item =>
                   string.Equals(item.Model, model, StringComparison.OrdinalIgnoreCase)))
        {
            model = $"新模型 {++suffix}";
        }

        var editor = new ModelPriceEditor(model);
        editor.SetCompactLayout(_isCompactLayout);
        editor.PropertyChanged += OnModelPriceChanged;
        ModelPrices.Add(editor);
        _pricesDirty = true;
    }

    public void RemoveModelPrice(ModelPriceEditor editor)
    {
        ArgumentNullException.ThrowIfNull(editor);
        editor.PropertyChanged -= OnModelPriceChanged;
        ModelPrices.Remove(editor);
        _pricesDirty = true;
    }

    public void SetCodexRootPath(string path)
    {
        CodexRootPath = path?.Trim() ?? string.Empty;
    }

    public void SetCompactLayout(bool isCompact)
    {
        _isCompactLayout = isCompact;
        foreach (var price in ModelPrices)
        {
            price.SetCompactLayout(isCompact);
        }
    }

    public void ReportError(string title, string message)
    {
        ShowMessage(title, message, InfoBarSeverity.Error);
    }

    public void UpdateLiquidGlassStatus(
        string state,
        string detail)
    {
        GlassRendererState = state;
        GlassRendererDetail = detail;
    }

    partial void OnSelectedThemeChanged(string value)
    {
        if (!_isInitializing)
        {
            ThemeChangeRequested?.Invoke(this, value);
        }
    }

    partial void OnGlassOpacityChanged(double value)
    {
        if (!_isInitializing)
        {
            GlassPreferencesChangeRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnSelectedGlassQualityChanged(string value)
    {
        if (!_isInitializing)
        {
            GlassPreferencesChangeRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnMaximumGlassFrameRateChanged(double value)
    {
        if (!_isInitializing)
        {
            GlassPreferencesChangeRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    partial void OnSelectedCurrencyChanged(string value)
    {
        OnPropertyChanged(nameof(CanRefreshExchangeRate));
        RefreshExchangeRateCommand.NotifyCanExecuteChanged();
        if (!_initialized || _isUpdatingCurrencies)
        {
            return;
        }

        _ = LoadExchangeRateAsync(forceRefresh: false);
    }

    partial void OnIsAutomaticExchangeRateChanged(bool value)
    {
        OnPropertyChanged(nameof(IsManualExchangeRate));
        OnPropertyChanged(nameof(CanRefreshExchangeRate));
        RefreshExchangeRateCommand.NotifyCanExecuteChanged();

        if (_initialized && value)
        {
            _ = LoadExchangeRateAsync(forceRefresh: false);
        }
        else if (_initialized)
        {
            UpdateManualRateSummary();
        }
    }

    partial void OnManualExchangeRateEditorChanged(double value)
    {
        if (_initialized && !IsAutomaticExchangeRate)
        {
            UpdateManualRateSummary();
        }
    }

    partial void OnIsScanningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanScan));
    }

    partial void OnIsRefreshingExchangeRateChanged(bool value)
    {
        OnPropertyChanged(nameof(CanRefreshExchangeRate));
        RefreshExchangeRateCommand.NotifyCanExecuteChanged();
    }

    private async Task RunImportAsync(bool rebuild)
    {
        try
        {
            IsScanning = true;
            HasScanWarning = false;
            SyncState = rebuild ? "正在重建索引" : "正在同步";
            ScanProgressAccessibleText = SyncState;
            var settings = BuildSettings();

            var progress = new Progress<ImportProgress>(value =>
            {
                var total = Math.Max(value.TotalFiles, 1);
                ScanProgressAccessibleText =
                    $"已处理 {value.FilesProcessed:N0} / {total:N0} 个文件，当前 {Path.GetFileName(value.CurrentFile)}";
                SyncState = value.TotalFiles > 0
                    ? $"正在同步 {value.FilesProcessed:N0}/{value.TotalFiles:N0}"
                    : "正在发现日志";
            });

            var result = await ApplyDataSettingsAsync(
                settings,
                runScan: true,
                forceRebuild: rebuild,
                progress: progress) ??
                throw new InvalidOperationException(
                    "The importer did not return a synchronization result.");

            IndexedEventsText =
                result.InsertedEvents == 0
                    ? "没有新增事件"
                    : $"新增 {result.InsertedEvents:N0}";
            LastSyncText = result.CompletedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            HasScanWarning = result.SkippedFiles > 0 || result.Warnings.Count > 0;
            SyncState = HasScanWarning ? "同步完成，存在警告" : "已同步";
            DataHealthText = HasScanWarning
                ? $"跳过 {result.SkippedFiles:N0} 个文件"
                : "正常";
            ScanProgressAccessibleText =
                $"同步完成，扫描 {result.FilesScanned:N0} 个文件，新增 {result.InsertedEvents:N0} 个事件";

            ShowMessage(
                HasScanWarning ? "同步完成，部分日志被跳过" : "同步完成",
                HasScanWarning
                    ? string.Join(Environment.NewLine, result.Warnings.Take(3))
                    : $"扫描 {result.FilesScanned:N0} 个文件，新增 {result.InsertedEvents:N0} 个事件，忽略 {result.DuplicateEvents:N0} 个重复事件。",
                HasScanWarning ? InfoBarSeverity.Warning : InfoBarSeverity.Success);
        }
        catch (Exception ex)
        {
            HasScanWarning = true;
            SyncState = "同步失败";
            DataHealthText = "需要处理";
            ScanProgressAccessibleText = "同步失败";
            ReportError("无法同步 Codex 日志", ex.Message);
        }
        finally
        {
            IsScanning = false;
        }
    }

    private async Task<ImportResult?> ApplyDataSettingsAsync(
        AppSettings settings,
        bool runScan,
        bool forceRebuild,
        IProgress<ImportProgress>? progress)
    {
        var previousSettings = await _settingsService.LoadAsync();
        var pathChanged = false;
        var settingsSaved = false;
        try
        {
            // Configure validates the candidate root before changing the active
            // importer or clearing any indexed data.
            pathChanged = await _importer.ConfigureDataPathAsync(
                settings.CodexDataPath);

            ImportResult? result = null;
            if (runScan)
            {
                result = forceRebuild || pathChanged
                    ? await _importer.RebuildAsync(progress)
                    : await _importer.ScanAsync(progress);
            }
            else if (pathChanged)
            {
                _ = await _importer.RebuildAsync();
            }

            // Persist only after the candidate path has been validated and its
            // index has been built successfully.
            await _settingsService.SaveAsync(settings);
            settingsSaved = true;
            await ApplyWatcherModeAsync(settings.AutoSync);
            return result;
        }
        catch
        {
            if (pathChanged && !settingsSaved)
            {
                await RestoreImporterStateBestEffortAsync(previousSettings);
            }

            throw;
        }
    }

    private async Task ApplyWatcherModeAsync(bool autoSync)
    {
        await _importer.StopWatchingAsync();
        if (autoSync)
        {
            await _importer.StartWatchingAsync();
        }
    }

    private async Task RestoreImporterStateBestEffortAsync(
        AppSettings previousSettings)
    {
        try
        {
            var restored = await _importer.ConfigureDataPathAsync(
                previousSettings.CodexDataPath);
            if (restored)
            {
                _ = await _importer.RebuildAsync();
            }

            await ApplyWatcherModeAsync(previousSettings.AutoSync);
        }
        catch
        {
            // Preserve the original failure; the next application start will
            // configure the importer from the last successfully saved settings.
        }
    }

    private async Task LoadExchangeRateAsync(bool forceRefresh)
    {
        if (!IsAutomaticExchangeRate)
        {
            UpdateManualRateSummary();
            return;
        }

        if (string.Equals(
                NormalizeCurrency(SelectedCurrency),
                "USD",
                StringComparison.OrdinalIgnoreCase))
        {
            ExchangeRateSummary = "1 USD = 1 USD";
            ExchangeRateUpdatedText = "美元基准，无需联网换算";
            return;
        }

        try
        {
            IsRefreshingExchangeRate = true;
            var snapshot = await _exchangeRateService.GetSnapshotAsync(forceRefresh);
            UpdateCurrencyList(snapshot);

            var currency = NormalizeCurrency(SelectedCurrency);
            var rate = await _exchangeRateService.ConvertFromUsdAsync(
                1m,
                currency,
                forceRefresh: false);
            ExchangeRateSummary = $"1 USD = {FormatRate(rate)} {currency}";
            ExchangeRateUpdatedText =
                $"{snapshot.PublishedAt.ToLocalTime():yyyy-MM-dd} ECB 参考汇率" +
                (snapshot.IsStale ? " · 当前使用缓存" : string.Empty);

            if (!string.IsNullOrWhiteSpace(snapshot.Warning))
            {
                ShowMessage("汇率提示", snapshot.Warning, InfoBarSeverity.Warning);
            }
        }
        catch (Exception ex)
        {
            ExchangeRateUpdatedText = "无法刷新，继续使用最近一次可用汇率";
            ShowMessage("ECB 汇率暂不可用", ex.Message, InfoBarSeverity.Warning);
        }
        finally
        {
            IsRefreshingExchangeRate = false;
        }
    }

    private void UpdateCurrencyList(ExchangeRateSnapshot snapshot)
    {
        var selected = NormalizeCurrency(SelectedCurrency);
        var currencies = snapshot.RatesFromEur.Keys
            .Append("EUR")
            .Append("USD")
            .Select(NormalizeCurrency)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToArray();

        _isUpdatingCurrencies = true;
        try
        {
            AvailableCurrencies.Clear();
            foreach (var currency in currencies)
            {
                AvailableCurrencies.Add(currency);
            }

            SelectedCurrency = currencies.Contains(selected, StringComparer.OrdinalIgnoreCase)
                ? selected
                : "USD";
        }
        finally
        {
            _isUpdatingCurrencies = false;
        }
    }

    private void UpdateManualRateSummary()
    {
        var currency = NormalizeCurrency(SelectedCurrency);
        if (!double.IsFinite(ManualExchangeRateEditor) ||
            ManualExchangeRateEditor <= 0)
        {
            ExchangeRateSummary = "请输入有效汇率";
            ExchangeRateUpdatedText = "手动汇率未保存";
            return;
        }

        ExchangeRateSummary =
            $"1 USD = {FormatRate(ManualExchangeRateEditor)} {currency}";
        ExchangeRateUpdatedText = "手动汇率";
    }

    private void ApplyHealth(SyncHealth health)
    {
        SyncState = health.State.ToString() switch
        {
            "Scanning" => "正在同步",
            "Watching" => "自动同步中",
            "Degraded" => "同步完成，存在警告",
            "Failed" => "同步异常",
            _ => "已就绪"
        };
        LastSyncText = health.LastSuccessfulSyncAt?.ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm:ss") ?? "尚未同步";
        IndexedEventsText = health.PendingFiles > 0
            ? $"待处理 {health.PendingFiles:N0}"
            : "没有待处理文件";
        HasScanWarning = health.SkippedFiles > 0 ||
                         string.Equals(
                             health.State.ToString(),
                             "Failed",
                             StringComparison.OrdinalIgnoreCase);
        DataHealthText = health.SkippedFiles > 0
            ? $"跳过 {health.SkippedFiles:N0} 个文件"
            : health.Message ?? "正常";
    }

    private void ValidatePrices()
    {
        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var editor in ModelPrices)
        {
            _ = editor.ToModelPrice();
            if (!models.Add(editor.Model.Trim()))
            {
                throw new InvalidOperationException(
                    $"模型“{editor.Model.Trim()}”存在重复价格。");
            }
        }
    }

    private AppSettings BuildSettings()
    {
        var manualRate = EditorToDecimal(ManualExchangeRateEditor, "手动汇率");
        if (manualRate <= 0)
        {
            throw new InvalidOperationException("手动汇率必须大于零。");
        }

        var path = CodexRootPath.Trim();
        if (path.Length == 0)
        {
            throw new InvalidOperationException("Codex 日志目录不能为空。");
        }

        return new AppSettings(
            path,
            NormalizeCurrency(SelectedCurrency),
            ResolveEnumByIntent<ExchangeRateMode>(
                IsAutomaticExchangeRate,
                "Automatic",
                "Auto",
                "Manual"),
            manualRate,
            ResolveThemeMode(SelectedTheme),
            Math.Clamp(GlassOpacity, 0.18d, 0.85d),
            IsAutoSyncEnabled,
            new LiquidGlassPreferences(
                ResolveGlassQuality(SelectedGlassQuality),
                Math.Clamp(
                    (int)Math.Round(MaximumGlassFrameRate),
                    15,
                    120)));
    }

    private void ReplaceModelPrices(IReadOnlyList<ModelPrice> prices)
    {
        _isPopulatingPrices = true;
        try
        {
            foreach (ModelPriceEditor editor in ModelPrices)
            {
                editor.PropertyChanged -= OnModelPriceChanged;
            }

            ModelPrices.Clear();
            _persistedModels.Clear();
            foreach (ModelPrice price in prices)
            {
                var editor = new ModelPriceEditor(price);
                editor.SetCompactLayout(_isCompactLayout);
                editor.PropertyChanged += OnModelPriceChanged;
                ModelPrices.Add(editor);
                _persistedModels.Add(price.Model);
            }

            _pricesDirty = false;
        }
        finally
        {
            _isPopulatingPrices = false;
        }
    }

    private void OnModelPriceChanged(
        object? sender,
        PropertyChangedEventArgs eventArgs)
    {
        if (_isPopulatingPrices ||
            eventArgs.PropertyName is not (
                nameof(ModelPriceEditor.Model) or
                nameof(ModelPriceEditor.InputPriceEditor) or
                nameof(ModelPriceEditor.CacheReadPriceEditor) or
                nameof(ModelPriceEditor.CacheWritePriceEditor) or
                nameof(ModelPriceEditor.OutputPriceEditor)))
        {
            return;
        }

        _pricesDirty = true;
    }

    private void ApplyModelsDevSync(ModelsDevPricingSyncResult? result)
    {
        if (result is null)
        {
            ModelsDevSyncSummary = "等待本次启动同步";
            ModelsDevSyncDetail = "仅为本机日志中已检测到的模型获取价格";
            return;
        }

        if (result.DetectedModelCount == 0)
        {
            ModelsDevSyncSummary = "未检测到可同步的模型";
            ModelsDevSyncDetail = "本次启动未请求 models.dev";
            return;
        }

        ModelsDevSyncSummary = result.UsedCache
            ? $"models.dev 缓存命中 {result.MatchedModelCount}/{result.DetectedModelCount}"
            : $"models.dev 命中 {result.MatchedModelCount}/{result.DetectedModelCount}";

        var details = new List<string>();
        if (result.FetchedAt is { } fetchedAt)
        {
            details.Add(
                result.UsedCache
                    ? $"缓存时间 {fetchedAt.ToLocalTime():yyyy-MM-dd HH:mm}"
                    : $"获取时间 {fetchedAt.ToLocalTime():yyyy-MM-dd HH:mm}");
        }
        else
        {
            details.Add("网络不可用，现有价格未改变");
        }

        if (result.ManualOverrideCount > 0)
        {
            details.Add($"{result.ManualOverrideCount} 个手动价格保持覆盖");
        }

        int unmatched = Math.Max(
            result.DetectedModelCount - result.MatchedModelCount,
            0);
        if (unmatched > 0)
        {
            details.Add($"{unmatched} 个模型暂无价格");
        }

        ModelsDevSyncDetail = string.Join(" · ", details);
    }

    private static string ThemeToDisplayName(AppThemeMode mode)
    {
        return mode.ToString() switch
        {
            "Light" => LightTheme,
            "Dark" => DarkTheme,
            _ => SystemTheme
        };
    }

    private static AppThemeMode ResolveThemeMode(string displayName)
    {
        var intent = displayName switch
        {
            LightTheme => "Light",
            DarkTheme => "Dark",
            _ => "System"
        };
        return ResolveEnumByName<AppThemeMode>(intent);
    }

    private static string GlassQualityToDisplayName(
        LiquidGlassQualityMode quality) =>
        quality switch
        {
            LiquidGlassQualityMode.High => HighGlassQuality,
            LiquidGlassQualityMode.EnergySaver => EnergySaverGlassQuality,
            _ => AutomaticGlassQuality,
        };

    private static LiquidGlassQualityMode ResolveGlassQuality(
        string displayName) =>
        displayName switch
        {
            HighGlassQuality => LiquidGlassQualityMode.High,
            EnergySaverGlassQuality => LiquidGlassQualityMode.EnergySaver,
            _ => LiquidGlassQualityMode.Auto,
        };

    private static bool IsAutomaticMode(ExchangeRateMode mode)
    {
        var name = mode.ToString();
        return name.Contains("Auto", StringComparison.OrdinalIgnoreCase);
    }

    private static TEnum ResolveEnumByIntent<TEnum>(
        bool automatic,
        params string[] names)
        where TEnum : struct, Enum
    {
        var candidates = automatic
            ? names.Where(name =>
                name.Contains("Auto", StringComparison.OrdinalIgnoreCase))
            : names.Where(name =>
                name.Contains("Manual", StringComparison.OrdinalIgnoreCase));

        foreach (var candidate in candidates)
        {
            if (Enum.TryParse<TEnum>(candidate, true, out var parsed))
            {
                return parsed;
            }
        }

        var values = Enum.GetValues<TEnum>();
        return values[automatic ? 0 : values.Length - 1];
    }

    private static TEnum ResolveEnumByName<TEnum>(string name)
        where TEnum : struct, Enum
    {
        return Enum.TryParse<TEnum>(name, true, out var parsed)
            ? parsed
            : Enum.GetValues<TEnum>()[0];
    }

    private static string NormalizeCurrency(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? "USD"
            : value.Trim().ToUpperInvariant();
    }

    private static double DecimalToEditor(decimal value, double fallback)
    {
        try
        {
            return checked((double)value);
        }
        catch (OverflowException)
        {
            return fallback;
        }
    }

    private static string FormatRate(decimal value) =>
        value.ToString("0.######", System.Globalization.CultureInfo.CurrentCulture);

    private static string FormatRate(double value) =>
        value.ToString("0.######", System.Globalization.CultureInfo.CurrentCulture);

    private static decimal EditorToDecimal(double value, string fieldName)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new InvalidOperationException($"{fieldName}必须是非负数字。");
        }

        return checked((decimal)value);
    }

    private void ShowMessage(
        string title,
        string message,
        InfoBarSeverity severity)
    {
        StatusTitle = title;
        StatusMessage = string.IsNullOrWhiteSpace(message) ? "操作未完成。" : message;
        MessageSeverity = severity;
        IsMessageOpen = true;
    }
}

public sealed partial class ModelPriceEditor : ObservableObject
{
    public ModelPriceEditor(string model)
        : this(
            new ModelPrice(
                model,
                0m,
                0m,
                0m,
                0m,
                DateTimeOffset.UtcNow))
    {
    }

    public ModelPriceEditor(ModelPrice price)
    {
        Model = price.Model;
        InputPriceEditor = checked((double)price.InputUsdPerMillion);
        CacheReadPriceEditor = checked((double)price.CachedInputUsdPerMillion);
        CacheWritePriceEditor = checked((double)price.CacheWriteUsdPerMillion);
        OutputPriceEditor = checked((double)price.OutputUsdPerMillion);
    }

    [ObservableProperty]
    public partial string Model { get; set; }

    [ObservableProperty]
    public partial double InputPriceEditor { get; set; }

    [ObservableProperty]
    public partial double CacheReadPriceEditor { get; set; }

    [ObservableProperty]
    public partial double CacheWritePriceEditor { get; set; }

    [ObservableProperty]
    public partial double OutputPriceEditor { get; set; }

    [ObservableProperty]
    public partial string? CompactModelHeader { get; set; }

    [ObservableProperty]
    public partial string? CompactInputHeader { get; set; }

    [ObservableProperty]
    public partial string? CompactCacheReadHeader { get; set; }

    [ObservableProperty]
    public partial string? CompactCacheWriteHeader { get; set; }

    [ObservableProperty]
    public partial string? CompactOutputHeader { get; set; }

    public void SetCompactLayout(bool compact)
    {
        CompactModelHeader = compact ? "模型" : null;
        CompactInputHeader = compact ? "输入" : null;
        CompactCacheReadHeader = compact ? "缓存读取" : null;
        CompactCacheWriteHeader = compact ? "缓存写入" : null;
        CompactOutputHeader = compact ? "输出" : null;
    }

    public ModelPrice ToModelPrice()
    {
        var model = Model?.Trim();
        if (string.IsNullOrWhiteSpace(model))
        {
            throw new InvalidOperationException("模型名称不能为空。");
        }

        return new ModelPrice(
            model,
            ToPrice(InputPriceEditor, "输入价格"),
            ToPrice(CacheReadPriceEditor, "缓存读取价格"),
            ToPrice(CacheWritePriceEditor, "缓存写入价格"),
            ToPrice(OutputPriceEditor, "输出价格"),
            DateTimeOffset.UtcNow);
    }

    private static decimal ToPrice(double value, string fieldName)
    {
        if (!double.IsFinite(value) || value < 0)
        {
            throw new InvalidOperationException($"{fieldName}必须是非负数字。");
        }

        return checked((decimal)value);
    }
}
