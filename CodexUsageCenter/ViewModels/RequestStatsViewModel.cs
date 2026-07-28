using System.Collections.ObjectModel;
using System.Globalization;
using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodexUsageCenter.ViewModels;

public sealed record RequestDateRangeOption(string Label, DatePreset Preset);

public sealed record RequestUsageItem(
    string EventKey,
    string ThreadId,
    string SessionName,
    DateTimeOffset OccurredAt,
    string Model,
    ulong InputTokens,
    ulong CachedInputTokens,
    ulong CacheWriteInputTokens,
    ulong OutputTokens,
    ulong ReasoningOutputTokens,
    decimal? CostUsd,
    decimal? CostDisplayValue,
    string CurrencyCode,
    string PriceBasis)
{
    public ulong FreshInputTokens
    {
        get
        {
            var cachedTokens = checked(CachedInputTokens + CacheWriteInputTokens);
            return InputTokens > cachedTokens ? InputTokens - cachedTokens : 0UL;
        }
    }

    public ulong TotalTokens => checked(InputTokens + OutputTokens);

    public string TimestampText =>
        OccurredAt.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    public string RawTimestamp => OccurredAt.ToString("O", CultureInfo.InvariantCulture);

    public string InputDisplay => FormatTokens(InputTokens);

    public string CachedInputDisplay => FormatTokens(CachedInputTokens);

    public string CacheWriteDisplay => FormatTokens(CacheWriteInputTokens);

    public string FreshInputDisplay => FormatTokens(FreshInputTokens);

    public string OutputDisplay => FormatTokens(OutputTokens);

    public string ReasoningDisplay => ReasoningOutputTokens == 0
        ? "日志未提供"
        : FormatTokens(ReasoningOutputTokens);

    public string TotalDisplay => FormatTokens(TotalTokens);

    public string CostDisplay => CostDisplayValue is null
        ? "—"
        : string.Equals(CurrencyCode, "USD", StringComparison.OrdinalIgnoreCase)
            ? CostDisplayValue.Value.ToString(
                "$0.0000",
                CultureInfo.GetCultureInfo("en-US"))
            : $"{CurrencyCode} {CostDisplayValue.Value:0.0000}";

    public string CacheHitDisplay => InputTokens == 0
        ? "—"
        : ((decimal)CachedInputTokens / InputTokens).ToString("P1", CultureInfo.CurrentCulture);

    public string AccessibleSummary =>
        $"{TimestampText}，模型 {Model}，会话 {SessionName}，输入 {InputDisplay} Tokens，" +
        $"输出 {OutputDisplay} Tokens，费用 {CostDisplay}";

    public static RequestUsageItem FromDomain(
        UsageEvent usageEvent,
        MoneyEstimate? estimate,
        ModelPrice? price,
        decimal? displayRate,
        string currencyCode)
    {
        ArgumentNullException.ThrowIfNull(usageEvent);
        var tokens = usageEvent.Tokens;
        var sessionName = usageEvent.SessionId.Length <= 18
            ? $"会话 {usageEvent.SessionId}"
            : $"会话 {usageEvent.SessionId[..8]}…{usageEvent.SessionId[^6..]}";
        var priceBasis = price is null
            ? $"{usageEvent.Model} · 未设置价格，费用不可估算"
            : $"{price.Model} · 输入 ${price.InputUsdPerMillion:0.####} / " +
              $"缓存读取 ${price.CachedInputUsdPerMillion:0.####} / " +
              $"缓存写入 ${price.CacheWriteUsdPerMillion:0.####} / " +
              $"输出 ${price.OutputUsdPerMillion:0.####}（每 1M Tokens）";

        return new RequestUsageItem(
            usageEvent.EventKey,
            usageEvent.SessionId,
            sessionName,
            usageEvent.OccurredAt,
            usageEvent.Model,
            tokens.InputTokens,
            tokens.CachedInputTokens,
            tokens.CacheWriteInputTokens,
            tokens.OutputTokens,
            tokens.ReasoningOutputTokens,
            estimate?.CostUsd,
            estimate is not null && displayRate is not null
                ? checked(estimate.Value.CostUsd * displayRate.Value)
                : null,
            currencyCode,
            priceBasis);
    }

    private static string FormatTokens(ulong value) =>
        value.ToString("N0", CultureInfo.CurrentCulture);
}

public sealed class RequestStatsViewModel : ObservableObject
{
    public const string AllModelsLabel = "全部模型";
    private const int PageSize = 100;

    private readonly IUsageRepository _usageRepository;
    private readonly IPricingService _pricingService;
    private readonly ISettingsService _settingsService;
    private readonly IExchangeRateService _exchangeRateService;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private CancellationTokenSource? _activeLoadCancellation;
    private CancellationTokenSource? _filterDelayCancellation;
    private bool _initialized;
    private bool _updatingModelOptions;
    private RequestDateRangeOption _selectedDateRange;
    private string _selectedModel = AllModelsLabel;
    private string _sessionQuery = string.Empty;
    private DateTimeOffset? _customStartDate;
    private DateTimeOffset? _customEndDate;
    private RequestUsageItem? _selectedEvent;
    private bool _isRefreshing;
    private string _statusText = "正在准备请求记录…";
    private string _lastUpdatedText = "尚未同步";
    private int _offset;
    private long _totalCount;

    public RequestStatsViewModel(
        IUsageRepository usageRepository,
        IPricingService pricingService,
        ISettingsService settingsService,
        IExchangeRateService exchangeRateService)
    {
        _usageRepository = usageRepository;
        _pricingService = pricingService;
        _settingsService = settingsService;
        _exchangeRateService = exchangeRateService;

        DateRanges =
        [
            new("今天", DatePreset.Today),
            new("昨天", DatePreset.Yesterday),
            new("最近 7 天", DatePreset.Last7Days),
            new("最近 30 天", DatePreset.Last30Days),
            new("全部", DatePreset.All),
            new("自定义", DatePreset.Custom),
        ];
        _selectedDateRange = DateRanges[0];

        var today = DateTimeOffset.Now;
        _customStartDate = today.AddDays(-6);
        _customEndDate = today;

        ModelOptions.Add(AllModelsLabel);
        RefreshCommand = new AsyncRelayCommand(
            () => LoadPageAsync(reloadModels: true),
            () => !IsRefreshing);
        PreviousPageCommand = new AsyncRelayCommand(
            PreviousPageAsync,
            () => CanGoPrevious && !IsRefreshing);
        NextPageCommand = new AsyncRelayCommand(
            NextPageAsync,
            () => CanGoNext && !IsRefreshing);
        ClearSelectionCommand = new RelayCommand(
            () => SelectedEvent = null,
            () => SelectedEvent is not null);
    }

    public ObservableCollection<RequestDateRangeOption> DateRanges { get; }

    public ObservableCollection<string> ModelOptions { get; } = [];

    public ObservableCollection<RequestUsageItem> VisibleEvents { get; } = [];

    public IAsyncRelayCommand RefreshCommand { get; }

    public IAsyncRelayCommand PreviousPageCommand { get; }

    public IAsyncRelayCommand NextPageCommand { get; }

    public IRelayCommand ClearSelectionCommand { get; }

    public RequestDateRangeOption SelectedDateRange
    {
        get => _selectedDateRange;
        set
        {
            if (value is null || !SetProperty(ref _selectedDateRange, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsCustomRangeSelected));
            QueueFilterReload(reloadModels: true);
        }
    }

    public string SelectedModel
    {
        get => _selectedModel;
        set
        {
            value = string.IsNullOrWhiteSpace(value) ? AllModelsLabel : value;
            if (!SetProperty(ref _selectedModel, value) || _updatingModelOptions)
            {
                return;
            }

            QueueFilterReload(reloadModels: false);
        }
    }

    public string SessionQuery
    {
        get => _sessionQuery;
        set
        {
            if (SetProperty(ref _sessionQuery, value ?? string.Empty))
            {
                QueueFilterReload(reloadModels: false, delayMilliseconds: 280);
            }
        }
    }

    public DateTimeOffset? CustomStartDate
    {
        get => _customStartDate;
        set
        {
            if (SetProperty(ref _customStartDate, value) && IsCustomRangeSelected)
            {
                QueueFilterReload(reloadModels: true);
            }
        }
    }

    public DateTimeOffset? CustomEndDate
    {
        get => _customEndDate;
        set
        {
            if (SetProperty(ref _customEndDate, value) && IsCustomRangeSelected)
            {
                QueueFilterReload(reloadModels: true);
            }
        }
    }

    public RequestUsageItem? SelectedEvent
    {
        get => _selectedEvent;
        set
        {
            if (!SetProperty(ref _selectedEvent, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(HasNoSelection));
            ClearSelectionCommand.NotifyCanExecuteChanged();
        }
    }

    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (!SetProperty(ref _isRefreshing, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsNotRefreshing));
            OnPropertyChanged(nameof(HasNoResults));
            NotifyCommandStates();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string LastUpdatedText
    {
        get => _lastUpdatedText;
        private set => SetProperty(ref _lastUpdatedText, value);
    }

    public bool IsNotRefreshing => !IsRefreshing;

    public bool IsCustomRangeSelected => SelectedDateRange.Preset == DatePreset.Custom;

    public bool HasSelection => SelectedEvent is not null;

    public bool HasNoSelection => SelectedEvent is null;

    public bool HasNoResults => VisibleEvents.Count == 0 && !IsRefreshing;

    public bool CanGoPrevious => _offset > 0;

    public bool CanGoNext => (long)_offset + VisibleEvents.Count < _totalCount;

    public string PageDisplay
    {
        get
        {
            var totalPages = _totalCount == 0
                ? 1
                : ((_totalCount - 1) / PageSize) + 1;
            var currentPage = Math.Min((_offset / PageSize) + 1L, totalPages);
            return $"第 {currentPage:N0} / {totalPages:N0} 页";
        }
    }

    public async Task InitializeAsync()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await LoadPageAsync(reloadModels: true);
    }

    public Task RefreshAsync() => LoadPageAsync(reloadModels: true);

    private async Task PreviousPageAsync()
    {
        if (!CanGoPrevious)
        {
            return;
        }

        _offset = Math.Max(0, _offset - PageSize);
        NotifyPaginationChanged();
        await LoadPageAsync(reloadModels: false);
    }

    private async Task NextPageAsync()
    {
        if (!CanGoNext)
        {
            return;
        }

        _offset = checked(_offset + PageSize);
        NotifyPaginationChanged();
        await LoadPageAsync(reloadModels: false);
    }

    private void QueueFilterReload(bool reloadModels, int delayMilliseconds = 0)
    {
        if (!_initialized || _updatingModelOptions)
        {
            return;
        }

        _offset = 0;
        NotifyPaginationChanged();
        var cancellation = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _filterDelayCancellation, cancellation);
        previous?.Cancel();
        _ = ReloadAfterDelayAsync(cancellation, reloadModels, delayMilliseconds);
    }

    private async Task ReloadAfterDelayAsync(
        CancellationTokenSource owner,
        bool reloadModels,
        int delayMilliseconds)
    {
        try
        {
            if (delayMilliseconds > 0)
            {
                await Task.Delay(delayMilliseconds, owner.Token);
            }

            await LoadPageAsync(reloadModels, owner.Token);
        }
        catch (OperationCanceledException)
        {
            // A newer filter value superseded this request.
        }
        finally
        {
            Interlocked.CompareExchange(ref _filterDelayCancellation, null, owner);
            owner.Dispose();
        }
    }

    private async Task LoadPageAsync(
        bool reloadModels,
        CancellationToken cancellationToken = default)
    {
        var loadCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous = Interlocked.Exchange(ref _activeLoadCancellation, loadCancellation);
        previous?.Cancel();
        var enteredGate = false;

        try
        {
            await _refreshGate.WaitAsync(loadCancellation.Token);
            enteredGate = true;
            loadCancellation.Token.ThrowIfCancellationRequested();

            IsRefreshing = true;
            StatusText = "正在读取最新请求记录…";
            var previousSelectionKey = SelectedEvent?.EventKey;
            var range = ResolveDateRange();

            var pricesTask = _pricingService.GetPricesAsync(loadCancellation.Token);
            var settingsTask = _settingsService.LoadAsync(loadCancellation.Token);
            if (reloadModels || ModelOptions.Count <= 1)
            {
                var rollups = await _usageRepository.GetRollupsAsync(
                    range,
                    loadCancellation.Token);
                RebuildModelOptions(rollups.Select(item => item.Model));
            }

            var model = string.Equals(
                SelectedModel,
                AllModelsLabel,
                StringComparison.Ordinal)
                ? null
                : SelectedModel;
            var query = new UsageEventQuery(
                range,
                model,
                string.IsNullOrWhiteSpace(SessionQuery) ? null : SessionQuery.Trim(),
                _offset,
                PageSize,
                Descending: true);
            var page = await _usageRepository.GetUsageEventsAsync(
                query,
                loadCancellation.Token);

            if (page.Items.Count == 0 && page.TotalCount > 0 && _offset > 0)
            {
                _offset = 0;
                query = query with { Offset = 0 };
                page = await _usageRepository.GetUsageEventsAsync(
                    query,
                    loadCancellation.Token);
            }

            var prices = await pricesTask;
            var settings = await settingsTask;
            var currencyCode = NormalizeCurrency(settings.DisplayCurrency);
            var displayRate = await ResolveDisplayRateAsync(
                settings,
                loadCancellation.Token);
            var estimates = await Task.WhenAll(page.Items.Select(item =>
                _pricingService.EstimateCostAsync(
                    item.Model,
                    item.Tokens,
                    loadCancellation.Token)));
            loadCancellation.Token.ThrowIfCancellationRequested();

            VisibleEvents.Clear();
            for (var index = 0; index < page.Items.Count; index++)
            {
                var usageEvent = page.Items[index];
                var price = FindPrice(prices, usageEvent.Model);
                VisibleEvents.Add(RequestUsageItem.FromDomain(
                    usageEvent,
                    estimates[index],
                    price,
                    displayRate,
                    currencyCode));
            }

            _offset = page.Offset;
            _totalCount = Math.Max(0, page.TotalCount);
            SelectedEvent = previousSelectionKey is null
                ? null
                : VisibleEvents.FirstOrDefault(item => item.EventKey == previousSelectionKey);
            StatusText = _totalCount == 0
                ? "当前筛选条件下没有请求记录"
                : $"已加载 {VisibleEvents.Count:N0} 条，共 {_totalCount:N0} 条请求";
            LastUpdatedText = $"更新于 {DateTimeOffset.Now:HH:mm:ss}";
            OnPropertyChanged(nameof(HasNoResults));
            NotifyPaginationChanged();
        }
        catch (OperationCanceledException) when (loadCancellation.IsCancellationRequested)
        {
            // Superseded loads leave status ownership to the newest request.
        }
        catch (Exception exception)
        {
            StatusText = $"读取失败：{exception.Message}";
        }
        finally
        {
            if (enteredGate)
            {
                _refreshGate.Release();
            }

            if (ReferenceEquals(
                    Interlocked.CompareExchange(ref _activeLoadCancellation, null, loadCancellation),
                    loadCancellation))
            {
                IsRefreshing = false;
                OnPropertyChanged(nameof(HasNoResults));
            }

            loadCancellation.Dispose();
        }
    }

    private void RebuildModelOptions(IEnumerable<string> models)
    {
        var previousModel = SelectedModel;
        var normalizedModels = models
            .Where(model => !string.IsNullOrWhiteSpace(model))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(model => model, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        _updatingModelOptions = true;
        try
        {
            ModelOptions.Clear();
            ModelOptions.Add(AllModelsLabel);
            foreach (var model in normalizedModels)
            {
                ModelOptions.Add(model);
            }

            SelectedModel = ModelOptions.Any(model =>
                string.Equals(model, previousModel, StringComparison.OrdinalIgnoreCase))
                ? previousModel
                : AllModelsLabel;
        }
        finally
        {
            _updatingModelOptions = false;
        }
    }

    private DateRange ResolveDateRange()
    {
        if (SelectedDateRange.Preset != DatePreset.Custom)
        {
            return DateRange.FromPreset(
                SelectedDateRange.Preset,
                DateTimeOffset.UtcNow,
                TimeZoneInfo.Local);
        }

        var today = DateTime.Now.Date;
        var startDate = CustomStartDate?.LocalDateTime.Date ?? today;
        var endDate = (CustomEndDate?.LocalDateTime.Date ?? startDate).AddDays(1);
        if (endDate <= startDate)
        {
            (startDate, endDate) = (endDate.AddDays(-1), startDate.AddDays(1));
        }

        return new DateRange(
            ToUtc(startDate),
            ToUtc(endDate));
    }

    private static DateTimeOffset ToUtc(DateTime localDate)
    {
        var unspecified = DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified);
        return new DateTimeOffset(
            unspecified,
            TimeZoneInfo.Local.GetUtcOffset(unspecified)).ToUniversalTime();
    }

    private static ModelPrice? FindPrice(
        IEnumerable<ModelPrice> prices,
        string model)
    {
        var normalized = ModelNameNormalizer.Normalize(model);
        return prices.FirstOrDefault(price =>
            string.Equals(
                ModelNameNormalizer.Normalize(price.Model),
                normalized,
                StringComparison.Ordinal));
    }

    private async Task<decimal?> ResolveDisplayRateAsync(
        AppSettings settings,
        CancellationToken cancellationToken)
    {
        var currency = NormalizeCurrency(settings.DisplayCurrency);
        if (currency == "USD")
        {
            return 1m;
        }

        if (settings.ExchangeRateMode == ExchangeRateMode.Manual)
        {
            return settings.ManualUsdRate > 0m
                ? settings.ManualUsdRate
                : null;
        }

        try
        {
            return await _exchangeRateService.ConvertFromUsdAsync(
                1m,
                currency,
                forceRefresh: false,
                cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    private static string NormalizeCurrency(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? "USD"
            : value.Trim().ToUpperInvariant();

    private void NotifyPaginationChanged()
    {
        OnPropertyChanged(nameof(CanGoPrevious));
        OnPropertyChanged(nameof(CanGoNext));
        OnPropertyChanged(nameof(PageDisplay));
        NotifyCommandStates();
    }

    private void NotifyCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        PreviousPageCommand.NotifyCanExecuteChanged();
        NextPageCommand.NotifyCanExecuteChanged();
    }
}
