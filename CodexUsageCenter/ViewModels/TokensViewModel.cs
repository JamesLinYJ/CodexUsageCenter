using System.Collections.ObjectModel;
using System.Globalization;
using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodexUsageCenter.ViewModels;

public sealed class TokensViewModel : ObservableObject
{
    public const string AllModelsLabel = "全部模型";

    private readonly IUsageRepository? _usageRepository;
    private readonly List<UsageRollup> _loadedRollups = [];
    private CancellationTokenSource? _loadCancellation;
    private bool _initialized;
    private bool _isLoading;
    private bool _hasError;
    private bool _hasFilterWarning;
    private bool _isCustomDateRange;
    private string _errorMessage = string.Empty;
    private string _filterWarning = string.Empty;
    private string _selectedDateRange = "最近 7 天";
    private string _selectedModel = AllModelsLabel;
    private string _lastUpdatedDisplay = "尚未读取";
    private ulong _visibleCallCount;
    private ulong _totalInputTokens;
    private ulong _totalCachedTokens;
    private ulong _totalOutputTokens;
    private ulong _totalReasoningTokens;
    private bool _hasAnyReasoningData;
    private DateTimeOffset? _customStartDate = DateTimeOffset.Now.AddDays(-7);
    private DateTimeOffset? _customEndDate = DateTimeOffset.Now;

    public TokensViewModel(IUsageRepository usageRepository)
    {
        _usageRepository = usageRepository ??
            throw new ArgumentNullException(nameof(usageRepository));
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsLoading);
    }

    private TokensViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(
            static () => Task.CompletedTask,
            static () => false);
    }

    public ObservableCollection<string> DateRanges { get; } =
    [
        "今天",
        "昨天",
        "最近 7 天",
        "最近 30 天",
        "全部",
        "自定义"
    ];

    public ObservableCollection<string> AvailableModels { get; } = [AllModelsLabel];

    public ObservableCollection<TokenTrendPoint> TrendPoints { get; } = [];

    public ObservableCollection<ModelTokenBreakdown> ModelBreakdown { get; } = [];

    public IAsyncRelayCommand RefreshCommand { get; }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RefreshCommand.NotifyCanExecuteChanged();
                OnPropertyChanged(nameof(LoadingStatusText));
            }
        }
    }

    public bool HasError
    {
        get => _hasError;
        private set => SetProperty(ref _hasError, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        private set => SetProperty(ref _errorMessage, value);
    }

    public bool HasFilterWarning
    {
        get => _hasFilterWarning;
        private set => SetProperty(ref _hasFilterWarning, value);
    }

    public string FilterWarning
    {
        get => _filterWarning;
        private set => SetProperty(ref _filterWarning, value);
    }

    public string SelectedDateRange
    {
        get => _selectedDateRange;
        set
        {
            if (!SetProperty(ref _selectedDateRange, value))
            {
                return;
            }

            IsCustomDateRange = string.Equals(value, "自定义", StringComparison.Ordinal);
            RequestReload();
        }
    }

    public string SelectedModel
    {
        get => _selectedModel;
        set
        {
            if (SetProperty(ref _selectedModel, value))
            {
                ApplyFiltersSafely();
            }
        }
    }

    public bool IsCustomDateRange
    {
        get => _isCustomDateRange;
        private set => SetProperty(ref _isCustomDateRange, value);
    }

    public DateTimeOffset? CustomStartDate
    {
        get => _customStartDate;
        set
        {
            if (SetProperty(ref _customStartDate, value) && IsCustomDateRange)
            {
                RequestReload();
            }
        }
    }

    public DateTimeOffset? CustomEndDate
    {
        get => _customEndDate;
        set
        {
            if (SetProperty(ref _customEndDate, value) && IsCustomDateRange)
            {
                RequestReload();
            }
        }
    }

    public string SourceDisplayName => "本机 Codex 日志";

    public string LastUpdatedDisplay
    {
        get => _lastUpdatedDisplay;
        private set
        {
            if (SetProperty(ref _lastUpdatedDisplay, value))
            {
                OnPropertyChanged(nameof(DataStatusDisplay));
            }
        }
    }

    public ulong VisibleCallCount
    {
        get => _visibleCallCount;
        private set
        {
            if (SetProperty(ref _visibleCallCount, value))
            {
                OnPropertyChanged(nameof(DataStatusDisplay));
            }
        }
    }

    public ulong TotalInputTokens
    {
        get => _totalInputTokens;
        private set => SetProperty(ref _totalInputTokens, value);
    }

    public ulong TotalCachedTokens
    {
        get => _totalCachedTokens;
        private set => SetProperty(ref _totalCachedTokens, value);
    }

    public ulong TotalOutputTokens
    {
        get => _totalOutputTokens;
        private set => SetProperty(ref _totalOutputTokens, value);
    }

    public ulong TotalReasoningTokens
    {
        get => _totalReasoningTokens;
        private set => SetProperty(ref _totalReasoningTokens, value);
    }

    public bool HasAnyReasoningData
    {
        get => _hasAnyReasoningData;
        private set => SetProperty(ref _hasAnyReasoningData, value);
    }

    public string TotalInputDisplay => FormatCompact(TotalInputTokens);

    public string TotalCachedDisplay => FormatCompact(TotalCachedTokens);

    public string TotalOutputDisplay => FormatCompact(TotalOutputTokens);

    public string TotalReasoningDisplay =>
        HasAnyReasoningData
            ? FormatCompact(TotalReasoningTokens)
            : "日志未提供";

    public string TotalInputAccessibleLabel => $"输入 Tokens，{FormatExact(TotalInputTokens)}";

    public string TotalCachedAccessibleLabel => $"缓存命中 Tokens，{FormatExact(TotalCachedTokens)}";

    public string TotalOutputAccessibleLabel => $"输出 Tokens，{FormatExact(TotalOutputTokens)}";

    public string TotalReasoningAccessibleLabel =>
        HasAnyReasoningData
            ? $"Reasoning Tokens，{FormatExact(TotalReasoningTokens)}"
            : "Reasoning Tokens，日志未提供";

    public string ReasoningStatusText =>
        HasAnyReasoningData
            ? "只汇总日志明确记录的 reasoning_output_tokens；未记录部分不会估算。"
            : "日志未提供 reasoning_output_tokens；本页不会根据输出量估算。";

    public string DataStatusDisplay =>
        $"{SourceDisplayName} · {VisibleCallCount:N0} 次调用 · {LastUpdatedDisplay}";

    public string LoadingStatusText => IsLoading ? "正在读取 Token 数据" : "Token 数据已就绪";

    public string TrendAccessibilitySummary =>
        TrendPoints.Count == 0
            ? "当前筛选条件下没有 Token 趋势数据。"
            : $"Token 趋势包含 {TrendPoints.Count:N0} 个时间点。{ReasoningStatusText}";

    public static TokensViewModel CreateDesignTime() => new();

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        await ReloadAsync(cancellationToken);
    }

    public void CancelLoading()
    {
        _loadCancellation?.Cancel();
    }

    public static string FormatCompact(ulong value)
    {
        return value switch
        {
            >= 1_000_000_000_000 => $"{value / 1_000_000_000_000m:0.##}T",
            >= 1_000_000_000 => $"{value / 1_000_000_000m:0.##}B",
            >= 1_000_000 => $"{value / 1_000_000m:0.##}M",
            >= 1_000 => $"{value / 1_000m:0.##}K",
            _ => value.ToString("N0", CultureInfo.CurrentCulture)
        };
    }

    public static string FormatExact(ulong value) =>
        value.ToString("N0", CultureInfo.CurrentCulture);

    private Task RefreshAsync() => ReloadAsync(CancellationToken.None);

    private void RequestReload()
    {
        if (_initialized && _usageRepository is not null)
        {
            _ = ReloadAsync(CancellationToken.None);
        }
    }

    private async Task ReloadAsync(CancellationToken externalCancellation)
    {
        if (_usageRepository is null)
        {
            return;
        }

        _loadCancellation?.Cancel();

        if (!TryCreateSelectedRange(out DateRange range))
        {
            ClearAggregates();
            return;
        }

        CancellationTokenSource currentLoad =
            CancellationTokenSource.CreateLinkedTokenSource(externalCancellation);
        _loadCancellation = currentLoad;

        HasError = false;
        ErrorMessage = string.Empty;
        IsLoading = true;

        try
        {
            await _usageRepository.InitializeAsync(currentLoad.Token);
            IReadOnlyList<UsageRollup> rollups =
                await _usageRepository.GetRollupsAsync(range, currentLoad.Token);

            currentLoad.Token.ThrowIfCancellationRequested();

            _loadedRollups.Clear();
            _loadedRollups.AddRange(rollups);
            RebuildModelFilter();
            LastUpdatedDisplay = $"更新于 {DateTimeOffset.Now:HH:mm:ss}";
            ApplyFilters();
            HasError = false;
            ErrorMessage = string.Empty;
        }
        catch (OperationCanceledException) when (currentLoad.IsCancellationRequested)
        {
            // A newer date selection or refresh superseded this query.
        }
        catch (OverflowException)
        {
            ShowOverflowError();
        }
        catch (Exception exception)
        {
            HasError = true;
            ErrorMessage = $"读取 Token 数据失败：{exception.Message}";
            ClearAggregates();
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, currentLoad))
            {
                _loadCancellation = null;
                IsLoading = false;
            }

            currentLoad.Dispose();
        }
    }

    private bool TryCreateSelectedRange(out DateRange range)
    {
        HasFilterWarning = false;
        FilterWarning = string.Empty;

        if (!IsCustomDateRange)
        {
            DatePreset preset = SelectedDateRange switch
            {
                "今天" => DatePreset.Today,
                "昨天" => DatePreset.Yesterday,
                "最近 30 天" => DatePreset.Last30Days,
                "全部" => DatePreset.All,
                _ => DatePreset.Last7Days
            };
            range = DateRange.FromPreset(
                preset,
                DateTimeOffset.UtcNow,
                TimeZoneInfo.Local);
            return true;
        }

        if (CustomStartDate is null || CustomEndDate is null)
        {
            HasFilterWarning = true;
            FilterWarning = "请选择完整的自定义开始和结束日期。";
            range = default;
            return false;
        }

        if (CustomEndDate.Value.Date < CustomStartDate.Value.Date)
        {
            HasFilterWarning = true;
            FilterWarning = "自定义结束日期不能早于开始日期。";
            range = default;
            return false;
        }

        DateTimeOffset start = ToUtcDate(CustomStartDate.Value.Date);
        DateTimeOffset endExclusive = ToUtcDate(CustomEndDate.Value.Date.AddDays(1));
        range = new DateRange(start, endExclusive);
        return true;
    }

    private static DateTimeOffset ToUtcDate(DateTime date)
    {
        TimeZoneInfo timeZone = TimeZoneInfo.Local;
        DateTime unspecified = DateTime.SpecifyKind(date, DateTimeKind.Unspecified);
        TimeSpan offset = timeZone.GetUtcOffset(unspecified);
        return new DateTimeOffset(unspecified, offset).ToUniversalTime();
    }

    private void RebuildModelFilter()
    {
        string previousSelection = SelectedModel;

        AvailableModels.Clear();
        AvailableModels.Add(AllModelsLabel);

        foreach (string model in _loadedRollups
                     .Select(rollup => NormalizeModel(rollup.Model))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(model => model, StringComparer.CurrentCultureIgnoreCase))
        {
            AvailableModels.Add(model);
        }

        SelectedModel = AvailableModels.Any(
            model => string.Equals(model, previousSelection, StringComparison.OrdinalIgnoreCase))
                ? previousSelection
                : AllModelsLabel;
    }

    private void ApplyFiltersSafely()
    {
        if (IsLoading)
        {
            return;
        }

        try
        {
            ApplyFilters();
            HasError = false;
            ErrorMessage = string.Empty;
        }
        catch (OverflowException)
        {
            ShowOverflowError();
        }
    }

    private void ApplyFilters()
    {
        List<UsageRollup> filtered = _loadedRollups
            .Where(rollup =>
                string.Equals(SelectedModel, AllModelsLabel, StringComparison.Ordinal) ||
                string.Equals(
                    NormalizeModel(rollup.Model),
                    SelectedModel,
                    StringComparison.OrdinalIgnoreCase))
            .OrderBy(rollup => rollup.BucketStartUtc)
            .ToList();

        checked
        {
            VisibleCallCount = Sum(filtered, rollup => rollup.CallCount);
            TotalInputTokens = Sum(filtered, rollup => rollup.Tokens.InputTokens);
            TotalCachedTokens = Sum(filtered, rollup => rollup.Tokens.CachedInputTokens);
            TotalOutputTokens = Sum(filtered, rollup => rollup.Tokens.OutputTokens);
            TotalReasoningTokens =
                Sum(filtered, rollup => rollup.Tokens.ReasoningOutputTokens);
        }

        HasAnyReasoningData = TotalReasoningTokens > 0;
        RebuildTrend(filtered);
        RebuildModelBreakdown(filtered);
        RaiseSummaryProperties();
    }

    private void RebuildTrend(IReadOnlyCollection<UsageRollup> rollups)
    {
        TrendPoints.Clear();
        BucketGranularity granularity = SelectGranularity(rollups);

        foreach (IGrouping<DateTimeOffset, UsageRollup> group in rollups
                     .GroupBy(rollup => GetBucket(rollup.BucketStartUtc, granularity))
                     .OrderBy(group => group.Key))
        {
            ulong reasoning = Sum(
                group,
                rollup => rollup.Tokens.ReasoningOutputTokens);

            TrendPoints.Add(
                new TokenTrendPoint(
                    group.Key,
                    FormatBucketLabel(group.Key, granularity),
                    Sum(group, rollup => rollup.Tokens.InputTokens),
                    Sum(group, rollup => rollup.Tokens.CachedInputTokens),
                    Sum(group, rollup => rollup.Tokens.OutputTokens),
                    reasoning == 0 ? null : reasoning));
        }

        OnPropertyChanged(nameof(TrendPoints));
        OnPropertyChanged(nameof(TrendAccessibilitySummary));
    }

    private void RebuildModelBreakdown(IReadOnlyCollection<UsageRollup> rollups)
    {
        ModelBreakdown.Clear();

        var totals = rollups
            .GroupBy(rollup => NormalizeModel(rollup.Model), StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                ulong input = Sum(group, rollup => rollup.Tokens.InputTokens);
                ulong output = Sum(group, rollup => rollup.Tokens.OutputTokens);
                return new
                {
                    Model = group.Key,
                    Input = input,
                    Cached = Sum(group, rollup => rollup.Tokens.CachedInputTokens),
                    Output = output,
                    Total = checked(input + output)
                };
            })
            .OrderByDescending(item => item.Total)
            .ToList();

        ulong grandTotal = Sum(totals, item => item.Total);

        foreach (var item in totals)
        {
            decimal share = grandTotal == 0
                ? 0
                : (decimal)item.Total / grandTotal;

            ModelBreakdown.Add(
                new ModelTokenBreakdown(
                    item.Model,
                    item.Input,
                    item.Cached,
                    item.Output,
                    item.Total,
                    (double)(share * 100m)));
        }

        OnPropertyChanged(nameof(ModelBreakdown));
    }

    private BucketGranularity SelectGranularity(
        IReadOnlyCollection<UsageRollup> rollups)
    {
        if (SelectedDateRange is "今天" or "昨天")
        {
            return BucketGranularity.Hour;
        }

        if (rollups.Count == 0)
        {
            return BucketGranularity.Day;
        }

        TimeSpan span = rollups.Max(rollup => rollup.BucketStartUtc) -
                        rollups.Min(rollup => rollup.BucketStartUtc);

        if (span <= TimeSpan.FromDays(2))
        {
            return BucketGranularity.Hour;
        }

        return span > TimeSpan.FromDays(120)
            ? BucketGranularity.Month
            : BucketGranularity.Day;
    }

    private static DateTimeOffset GetBucket(
        DateTimeOffset timestamp,
        BucketGranularity granularity)
    {
        DateTimeOffset local = timestamp.ToLocalTime();

        return granularity switch
        {
            BucketGranularity.Hour =>
                new DateTimeOffset(
                    local.Year,
                    local.Month,
                    local.Day,
                    local.Hour,
                    0,
                    0,
                    local.Offset),
            BucketGranularity.Month =>
                new DateTimeOffset(
                    local.Year,
                    local.Month,
                    1,
                    0,
                    0,
                    0,
                    local.Offset),
            _ =>
                new DateTimeOffset(
                    local.Year,
                    local.Month,
                    local.Day,
                    0,
                    0,
                    0,
                    local.Offset)
        };
    }

    private static string FormatBucketLabel(
        DateTimeOffset bucket,
        BucketGranularity granularity)
    {
        return granularity switch
        {
            BucketGranularity.Hour => bucket.ToString("MM-dd HH:mm", CultureInfo.CurrentCulture),
            BucketGranularity.Month => bucket.ToString("yyyy-MM", CultureInfo.CurrentCulture),
            _ => bucket.ToString("MM-dd", CultureInfo.CurrentCulture)
        };
    }

    private static string NormalizeModel(string model) =>
        string.IsNullOrWhiteSpace(model) ? "未知模型" : model.Trim();

    private static ulong Sum<T>(
        IEnumerable<T> items,
        Func<T, ulong> selector)
    {
        ulong result = 0;

        checked
        {
            foreach (T item in items)
            {
                result += selector(item);
            }
        }

        return result;
    }

    private void RaiseSummaryProperties()
    {
        OnPropertyChanged(nameof(TotalInputDisplay));
        OnPropertyChanged(nameof(TotalCachedDisplay));
        OnPropertyChanged(nameof(TotalOutputDisplay));
        OnPropertyChanged(nameof(TotalReasoningDisplay));
        OnPropertyChanged(nameof(TotalInputAccessibleLabel));
        OnPropertyChanged(nameof(TotalCachedAccessibleLabel));
        OnPropertyChanged(nameof(TotalOutputAccessibleLabel));
        OnPropertyChanged(nameof(TotalReasoningAccessibleLabel));
        OnPropertyChanged(nameof(ReasoningStatusText));
        OnPropertyChanged(nameof(DataStatusDisplay));
        OnPropertyChanged(nameof(TrendAccessibilitySummary));
    }

    private void ClearAggregates()
    {
        VisibleCallCount = 0;
        TotalInputTokens = 0;
        TotalCachedTokens = 0;
        TotalOutputTokens = 0;
        TotalReasoningTokens = 0;
        HasAnyReasoningData = false;
        TrendPoints.Clear();
        ModelBreakdown.Clear();
        RaiseSummaryProperties();
        OnPropertyChanged(nameof(TrendPoints));
        OnPropertyChanged(nameof(ModelBreakdown));
    }

    private void ShowOverflowError()
    {
        HasError = true;
        ErrorMessage =
            "Token 汇总超出 UInt64 范围。当前结果已停止计算，原始数据没有被修改。";
        ClearAggregates();
    }

    private enum BucketGranularity
    {
        Hour,
        Day,
        Month
    }
}

public sealed class TokenTrendPoint
{
    public TokenTrendPoint(
        DateTimeOffset timestamp,
        string label,
        ulong inputTokens,
        ulong cachedTokens,
        ulong outputTokens,
        ulong? reasoningTokens)
    {
        Timestamp = timestamp;
        Label = label;
        InputTokens = inputTokens;
        CachedTokens = cachedTokens;
        OutputTokens = outputTokens;
        ReasoningTokens = reasoningTokens;
    }

    public DateTimeOffset Timestamp { get; }

    public string Label { get; }

    public ulong InputTokens { get; }

    public ulong CachedTokens { get; }

    public ulong OutputTokens { get; }

    public ulong? ReasoningTokens { get; }

    public string InputDisplay => TokensViewModel.FormatExact(InputTokens);

    public string CachedDisplay => TokensViewModel.FormatExact(CachedTokens);

    public string OutputDisplay => TokensViewModel.FormatExact(OutputTokens);

    public string ReasoningDisplay =>
        ReasoningTokens.HasValue
            ? TokensViewModel.FormatExact(ReasoningTokens.Value)
            : "日志未提供";

    public string AccessibilityLabel =>
        $"{Label}，输入 {InputDisplay}，缓存命中 {CachedDisplay}，输出 {OutputDisplay}，Reasoning {ReasoningDisplay}";
}

public sealed class ModelTokenBreakdown
{
    public ModelTokenBreakdown(
        string model,
        ulong inputTokens,
        ulong cachedTokens,
        ulong outputTokens,
        ulong totalTokens,
        double sharePercent)
    {
        Model = model;
        InputTokens = inputTokens;
        CachedTokens = cachedTokens;
        OutputTokens = outputTokens;
        TotalTokens = totalTokens;
        SharePercent = sharePercent;
    }

    public string Model { get; }

    public ulong InputTokens { get; }

    public ulong CachedTokens { get; }

    public ulong OutputTokens { get; }

    public ulong TotalTokens { get; }

    public double SharePercent { get; }

    public string TotalDisplay => TokensViewModel.FormatCompact(TotalTokens);

    public string ShareDisplay => $"{SharePercent:0.#}%";

    public string DetailDisplay =>
        $"输入 {TokensViewModel.FormatCompact(InputTokens)} · 缓存 {TokensViewModel.FormatCompact(CachedTokens)} · 输出 {TokensViewModel.FormatCompact(OutputTokens)}";

    public string AccessibilityLabel =>
        $"{Model}，占总 Token {ShareDisplay}，总计 {TokensViewModel.FormatExact(TotalTokens)}，输入 {TokensViewModel.FormatExact(InputTokens)}，缓存命中 {TokensViewModel.FormatExact(CachedTokens)}，输出 {TokensViewModel.FormatExact(OutputTokens)}";
}
