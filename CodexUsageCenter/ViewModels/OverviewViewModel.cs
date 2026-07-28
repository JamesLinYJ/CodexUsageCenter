using System.Collections.ObjectModel;
using System.Globalization;
using CodexUsageCenter.Application;
using CodexUsageCenter.Controls;
using CodexUsageCenter.Domain;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace CodexUsageCenter.ViewModels;

public sealed partial class OverviewViewModel : ObservableObject
{
    private static readonly Color[] ChartPalette =
    [
        Color.FromArgb(255, 77, 145, 255),
        Color.FromArgb(255, 62, 220, 217),
        Color.FromArgb(255, 171, 111, 255),
        Color.FromArgb(255, 255, 190, 99),
        Color.FromArgb(255, 217, 227, 235),
        Color.FromArgb(255, 95, 229, 168),
    ];

    private readonly IDashboardService? _dashboardService;
    private readonly ISettingsService? _settingsService;
    private bool _isInitialized;

    public OverviewViewModel(
        IDashboardService dashboardService,
        ISettingsService settingsService)
    {
        _dashboardService = dashboardService;
        _settingsService = settingsService;
        InitializeOptions();
    }

    private OverviewViewModel()
    {
        InitializeOptions();
    }

    public ObservableCollection<DateRangeOption> DateRanges { get; } = [];

    public ObservableCollection<ResolutionOption> Resolutions { get; } = [];

    public ObservableCollection<KpiCardViewData> KpiCards { get; } = [];

    public ObservableCollection<ModelLegendViewData> ModelLegend { get; } = [];

    public ObservableCollection<RecentCallViewData> RecentCalls { get; } = [];

    public ObservableCollection<RecentRecordViewData> RecentRecords { get; } = [];

    [ObservableProperty]
    public partial DateRangeOption? SelectedDateRange { get; set; }

    [ObservableProperty]
    public partial ResolutionOption? SelectedResolution { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool HasError { get; set; }

    [ObservableProperty]
    public partial string ErrorMessage { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string SyncStatusText { get; set; } = "准备同步";

    [ObservableProperty]
    public partial string LastUpdatedText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string CurrencyCode { get; set; } = "USD";

    [ObservableProperty]
    public partial FeeMetricViewData TotalCost { get; set; } =
        FeeMetricViewData.Empty("区间估算费用");

    [ObservableProperty]
    public partial FeeMetricViewData TodayCost { get; set; } =
        FeeMetricViewData.Empty("今日估算费用");

    [ObservableProperty]
    public partial FeeMetricViewData AverageCost { get; set; } =
        FeeMetricViewData.Empty("平均每次费用");

    [ObservableProperty]
    public partial FeeMetricViewData Savings { get; set; } =
        FeeMetricViewData.Empty("缓存节省估算");

    [ObservableProperty]
    public partial IReadOnlyList<TrendChartPoint> TrendPoints { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<DonutChartSegment> DonutSegments { get; set; } = [];

    [ObservableProperty]
    public partial string TrendAccessibleSummary { get; set; } =
        "当前区间没有趋势数据";

    [ObservableProperty]
    public partial string DonutAccessibleSummary { get; set; } =
        "当前区间没有模型分布数据";

    [ObservableProperty]
    public partial string TotalTokensText { get; set; } = "0";

    public Visibility EmptyVisibility => IsEmpty && !IsLoading ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ContentVisibility => !IsEmpty || IsLoading ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ErrorVisibility => HasError ? Visibility.Visible : Visibility.Collapsed;

    public static OverviewViewModel CreateDesignTime()
    {
        var viewModel = new OverviewViewModel
        {
            _isInitialized = true,
            CurrencyCode = "USD",
            SyncStatusText = "已同步",
            LastUpdatedText = "刚刚更新",
        };

        viewModel.KpiCards.Add(new(
            "\uE9D9",
            "调用事件",
            "12,846",
            "所选区间",
            new SolidColorBrush(Color.FromArgb(85, 73, 133, 255)),
            "所选区间共有 12,846 次调用事件"));
        viewModel.KpiCards.Add(new(
            "\uECA5",
            "总 Tokens",
            "9.82M",
            "输入与输出",
            new SolidColorBrush(Color.FromArgb(85, 29, 213, 223)),
            "总 Token 9.82M"));
        viewModel.KpiCards.Add(new(
            "\uE74B",
            "输入 Tokens",
            "6.14M",
            "含缓存输入",
            new SolidColorBrush(Color.FromArgb(85, 73, 133, 255)),
            "输入 Token 6.14M"));
        viewModel.KpiCards.Add(new(
            "\uE74A",
            "输出 Tokens",
            "3.68M",
            "含推理输出",
            new SolidColorBrush(Color.FromArgb(85, 161, 94, 255)),
            "输出 Token 3.68M"));
        viewModel.KpiCards.Add(new(
            "\uE73F",
            "缓存 Tokens",
            "2.47M",
            "缓存读取",
            new SolidColorBrush(Color.FromArgb(85, 42, 206, 156)),
            "缓存 Token 2.47M"));
        viewModel.KpiCards.Add(new(
            "\uE9D2",
            "缓存命中率",
            "28.6%",
            "缓存 ÷ 输入",
            new SolidColorBrush(Color.FromArgb(85, 255, 157, 101)),
            "缓存命中率 28.6%"));

        viewModel.TotalCost = new("区间估算费用", "$128.43", "USD · 按当前价格");
        viewModel.TodayCost = new("今日估算费用", "$18.62", "本地时区");
        viewModel.AverageCost = new("平均每次费用", "$0.01", "按调用事件");
        viewModel.Savings = new("缓存节省估算", "$34.18", "相较全部非缓存输入");

        viewModel.TrendPoints =
        [
            new("00:00", 3.4m, 190_000, 0.18),
            new("04:00", 6.8m, 410_000, 0.26),
            new("08:00", 5.2m, 330_000, 0.17),
            new("12:00", 9.1m, 610_000, 0.34),
            new("16:00", 7.3m, 470_000, 0.28),
            new("20:00", 10.5m, 720_000, 0.41),
            new("24:00", 9.8m, 680_000, 0.36),
        ];
        viewModel.TrendAccessibleSummary = "7 个时间点，估算费用最高 USD 10.50，总 Token 最高 720,000";

        var sampleModels = new[]
        {
            ("gpt-5.4", 4_478_000UL, 45.6),
            ("gpt-5.3-codex", 2_229_000UL, 22.7),
            ("gpt-5.2", 1_552_000UL, 15.8),
            ("codex-mini", 962_000UL, 9.8),
            ("其他", 589_000UL, 6.0),
        };
        for (var index = 0; index < sampleModels.Length; index++)
        {
            var model = sampleModels[index];
            var brush = new SolidColorBrush(ChartPalette[index]);
            viewModel.ModelLegend.Add(new(model.Item1, $"{model.Item3:0.0}%", FormatTokens(model.Item2), brush));
        }

        viewModel.DonutSegments = sampleModels
            .Select((model, index) => new DonutChartSegment(model.Item1, model.Item2, model.Item3, ChartPalette[index]))
            .ToArray();
        viewModel.TotalTokensText = "9.82M";
        viewModel.DonutAccessibleSummary = "gpt-5.4 占 45.6%，gpt-5.3-codex 占 22.7%，其余模型占 31.7%";

        var sampleRecent = new[]
        {
            ("gpt-5.4", "14:35:22", 612_543UL, 198_745UL, 398_761UL, "$8.19", 0.324),
            ("gpt-5.3-codex", "14:32:18", 423_112UL, 147_000UL, 287_554UL, "$5.67", 0.347),
            ("codex-mini", "14:30:55", 256_981UL, 67_200UL, 198_744UL, "$3.25", 0.261),
            ("gpt-5.4", "14:21:47", 819_762UL, 241_804UL, 521_008UL, "$12.87", 0.295),
            ("gpt-5.2", "14:18:33", 191_442UL, 48_621UL, 129_387UL, "$2.64", 0.254),
        };
        for (var index = 0; index < sampleRecent.Length; index++)
        {
            var item = sampleRecent[index];
            var brush = new SolidColorBrush(ChartPalette[index % ChartPalette.Length]);
            viewModel.RecentCalls.Add(new(item.Item1, item.Item2, item.Item6, brush));
            viewModel.RecentRecords.Add(new(
                $"05-21 {item.Item2}",
                item.Item1,
                item.Item3.ToString("N0"),
                item.Item4.ToString("N0"),
                item.Item5.ToString("N0"),
                item.Item6,
                item.Item7.ToString("P1"),
                brush,
                $"{item.Item2}，{item.Item1}，总 Token {item.Item3 + item.Item5:N0}，估算费用 {item.Item6}"));
        }

        return viewModel;
    }

    public async Task InitializeAsync()
    {
        if (_isInitialized)
        {
            await RefreshAsync(CancellationToken.None);
            return;
        }

        _isInitialized = true;
        await RefreshAsync(CancellationToken.None);
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (_dashboardService is null || _settingsService is null)
        {
            return;
        }

        IsLoading = true;
        HasError = false;
        ErrorMessage = string.Empty;
        SyncStatusText = "正在同步…";

        try
        {
            var settings = await _settingsService.LoadAsync(cancellationToken);
            CurrencyCode = string.IsNullOrWhiteSpace(settings.DisplayCurrency)
                ? "USD"
                : settings.DisplayCurrency.ToUpperInvariant();

            var rangeOption = SelectedDateRange ?? DateRanges.First();
            var resolutionOption = SelectedResolution ?? Resolutions.First();
            var query = new DashboardQuery(
                rangeOption.CreateRange(),
                resolutionOption.Value,
                TimeZoneInfo.Local.Id,
                RecentLimit: 5);
            var snapshot = await _dashboardService.GetSnapshotAsync(query, cancellationToken);

            CurrencyCode = string.IsNullOrWhiteSpace(snapshot.Summary.CurrencyCode)
                ? CurrencyCode
                : snapshot.Summary.CurrencyCode.ToUpperInvariant();
            ApplySnapshot(snapshot, resolutionOption.Value);
            LastUpdatedText = $"更新于 {snapshot.GeneratedAt.ToLocalTime():HH:mm:ss}";
            SyncStatusText = "已同步";
            IsEmpty = snapshot.Summary.CallCount == 0 && snapshot.Summary.Tokens.TotalTokens == 0;
        }
        catch (OperationCanceledException)
        {
            SyncStatusText = "同步已取消";
        }
        catch (Exception exception)
        {
            HasError = true;
            ErrorMessage = $"无法刷新用量数据：{exception.Message}";
            SyncStatusText = "同步失败";
            IsEmpty = KpiCards.Count == 0;
        }
        finally
        {
            IsLoading = false;
        }
    }

    partial void OnSelectedDateRangeChanged(DateRangeOption? value)
    {
        if (_isInitialized && value is not null)
        {
            _ = RefreshCommand.ExecuteAsync(null);
        }
    }

    partial void OnSelectedResolutionChanged(ResolutionOption? value)
    {
        if (_isInitialized && value is not null)
        {
            _ = RefreshCommand.ExecuteAsync(null);
        }
    }

    partial void OnIsEmptyChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(ContentVisibility));
    }

    partial void OnIsLoadingChanged(bool value)
    {
        OnPropertyChanged(nameof(EmptyVisibility));
        OnPropertyChanged(nameof(ContentVisibility));
    }

    partial void OnHasErrorChanged(bool value)
    {
        OnPropertyChanged(nameof(ErrorVisibility));
    }

    private void ApplySnapshot(DashboardSnapshot snapshot, TimeResolution resolution)
    {
        var summary = snapshot.Summary;
        KpiCards.Clear();
        KpiCards.Add(CreateKpi(
            "\uE9D9",
            "调用事件",
            summary.CallCount.ToString("N0"),
            "非零 Token 增量",
            0,
            $"所选区间共有 {summary.CallCount:N0} 次调用事件"));
        KpiCards.Add(CreateKpi(
            "\uECA5",
            "总 Tokens",
            FormatTokens(summary.Tokens.TotalTokens),
            "输入与输出",
            1,
            $"总 Token {summary.Tokens.TotalTokens:N0}"));
        KpiCards.Add(CreateKpi(
            "\uE74B",
            "输入 Tokens",
            FormatTokens(summary.Tokens.InputTokens),
            "含缓存输入",
            0,
            $"输入 Token {summary.Tokens.InputTokens:N0}"));
        KpiCards.Add(CreateKpi(
            "\uE74A",
            "输出 Tokens",
            FormatTokens(summary.Tokens.OutputTokens),
            summary.Tokens.ReasoningOutputTokens > 0
                ? $"推理 {FormatTokens(summary.Tokens.ReasoningOutputTokens)}"
                : "日志未单列推理",
            2,
            $"输出 Token {summary.Tokens.OutputTokens:N0}"));
        KpiCards.Add(CreateKpi(
            "\uE73F",
            "缓存 Tokens",
            FormatTokens(summary.Tokens.CachedInputTokens),
            "缓存读取",
            5,
            $"缓存读取 Token {summary.Tokens.CachedInputTokens:N0}"));
        KpiCards.Add(CreateKpi(
            "\uE9D2",
            "缓存命中率",
            FormatPercent(summary.CacheHitRate),
            "缓存 ÷ 输入",
            3,
            summary.CacheHitRate is double hitRate
                ? $"缓存命中率 {hitRate:P1}"
                : "缓存命中率不可用"));

        TotalCost = new(
            "区间估算费用",
            FormatMoney(summary.EstimatedCostDisplay),
            $"{CurrencyCode} · 按当前价格");
        TodayCost = new(
            "今日估算费用",
            FormatMoney(summary.TodayCostDisplay),
            "本地时区");
        AverageCost = new(
            "平均每次费用",
            FormatMoney(summary.AverageCostDisplay),
            "按调用事件");
        Savings = new(
            "缓存节省估算",
            FormatMoney(summary.SavingsDisplay),
            "相较全部非缓存输入");

        TrendPoints = snapshot.Trend
            .Select(point => new TrendChartPoint(
                FormatBucket(point.BucketStart, resolution),
                point.CostDisplay ?? 0,
                point.Tokens.TotalTokens,
                point.CacheHitRate ?? 0))
            .ToArray();
        TrendAccessibleSummary = BuildTrendSummary(snapshot);

        ModelLegend.Clear();
        var segments = new List<DonutChartSegment>();
        for (var index = 0; index < snapshot.ModelShares.Count; index++)
        {
            var model = snapshot.ModelShares[index];
            var color = ChartPalette[index % ChartPalette.Length];
            var percentage = model.Percentage;
            ModelLegend.Add(new(
                model.Model,
                $"{percentage:0.0}%",
                FormatTokens(model.Tokens.TotalTokens),
                new SolidColorBrush(color)));
            segments.Add(new(
                model.Model,
                model.Tokens.TotalTokens,
                percentage,
                color));
        }

        DonutSegments = segments;
        TotalTokensText = FormatTokens(summary.Tokens.TotalTokens);
        DonutAccessibleSummary = snapshot.ModelShares.Count == 0
            ? "当前区间没有模型分布数据"
            : string.Join(
                "；",
                snapshot.ModelShares.Take(5).Select(model =>
                    $"{model.Model} 占 {model.Percentage:0.0}%"));

        RecentCalls.Clear();
        RecentRecords.Clear();
        for (var index = 0; index < snapshot.Recent.Count; index++)
        {
            var recent = snapshot.Recent[index];
            var color = ChartPalette[index % ChartPalette.Length];
            var brush = new SolidColorBrush(color);
            var cost = FormatMoney(recent.CostDisplay);
            RecentCalls.Add(new(
                recent.Model,
                recent.OccurredAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture),
                cost,
                brush));
            RecentRecords.Add(new(
                recent.OccurredAt.ToLocalTime().ToString("MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
                recent.Model,
                recent.Tokens.InputTokens.ToString("N0"),
                recent.Tokens.CachedInputTokens.ToString("N0"),
                recent.Tokens.OutputTokens.ToString("N0"),
                cost,
                FormatPercent(recent.CacheHitRate),
                brush,
                $"{recent.OccurredAt.ToLocalTime():g}，{recent.Model}，" +
                $"输入 {recent.Tokens.InputTokens:N0}，缓存 {recent.Tokens.CachedInputTokens:N0}，" +
                $"输出 {recent.Tokens.OutputTokens:N0}，估算费用 {cost}"));
        }
    }

    private void InitializeOptions()
    {
        DateRanges.Add(new("今天", DatePreset.Today));
        DateRanges.Add(new("昨天", DatePreset.Yesterday));
        DateRanges.Add(new("最近 7 天", DatePreset.Last7Days));
        DateRanges.Add(new("最近 30 天", DatePreset.Last30Days));
        DateRanges.Add(new("全部", DatePreset.All));
        SelectedDateRange = DateRanges[0];

        Resolutions.Add(new("按小时", TimeResolution.Hour));
        Resolutions.Add(new("按天", TimeResolution.Day));
        Resolutions.Add(new("按周", TimeResolution.Week));
        Resolutions.Add(new("按月", TimeResolution.Month));
        SelectedResolution = Resolutions[0];
    }

    private KpiCardViewData CreateKpi(
        string glyph,
        string label,
        string value,
        string detail,
        int colorIndex,
        string accessibleName)
    {
        return new(
            glyph,
            label,
            value,
            detail,
            new SolidColorBrush(Color.FromArgb(
                78,
                ChartPalette[colorIndex % ChartPalette.Length].R,
                ChartPalette[colorIndex % ChartPalette.Length].G,
                ChartPalette[colorIndex % ChartPalette.Length].B)),
            accessibleName);
    }

    private static string BuildTrendSummary(DashboardSnapshot snapshot)
    {
        if (snapshot.Trend.Count == 0)
        {
            return "当前区间没有趋势数据";
        }

        var maxTokens = snapshot.Trend.Max(point => point.Tokens.TotalTokens);
        var pricedPoints = snapshot.Trend.Where(point => point.CostDisplay.HasValue).ToArray();
        var costText = pricedPoints.Length == 0
            ? "费用缺少价格"
            : $"最高估算费用 {snapshot.Summary.CurrencyCode} {pricedPoints.Max(point => point.CostDisplay!.Value):N2}";
        return $"{snapshot.Trend.Count} 个时间点，{costText}，最高总 Token {maxTokens:N0}";
    }

    private string FormatMoney(decimal? amount)
    {
        if (!amount.HasValue)
        {
            return "—";
        }

        var symbol = CurrencyCode switch
        {
            "USD" => "$",
            "EUR" => "€",
            "CNY" => "¥",
            "JPY" => "¥",
            "GBP" => "£",
            "KRW" => "₩",
            _ => $"{CurrencyCode} ",
        };
        return $"{symbol}{amount.Value:N2}";
    }

    private static string FormatTokens(ulong value)
    {
        return value switch
        {
            >= 1_000_000_000_000UL => $"{value / 1_000_000_000_000d:0.##}T",
            >= 1_000_000_000UL => $"{value / 1_000_000_000d:0.##}B",
            >= 1_000_000UL => $"{value / 1_000_000d:0.##}M",
            >= 1_000UL => $"{value / 1_000d:0.##}K",
            _ => value.ToString("N0", CultureInfo.CurrentCulture),
        };
    }

    private static string FormatPercent(double? value)
    {
        return value.HasValue ? value.Value.ToString("P1", CultureInfo.CurrentCulture) : "—";
    }

    private static string FormatBucket(DateTimeOffset bucketStart, TimeResolution resolution)
    {
        var local = bucketStart.ToLocalTime();
        return resolution switch
        {
            TimeResolution.Hour => local.ToString("HH:mm", CultureInfo.CurrentCulture),
            TimeResolution.Day => local.ToString("MM-dd", CultureInfo.CurrentCulture),
            TimeResolution.Week => local.ToString("MM-dd", CultureInfo.CurrentCulture),
            TimeResolution.Month => local.ToString("yyyy-MM", CultureInfo.CurrentCulture),
            _ => local.ToString("g", CultureInfo.CurrentCulture),
        };
    }
}

public sealed record DateRangeOption(string Label, DatePreset Preset)
{
    public DateRange CreateRange()
    {
        var timeZone = TimeZoneInfo.Local;
        var localNow = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, timeZone);
        var today = localNow.Date;
        DateTime startLocal;
        DateTime endLocal;

        switch (Preset)
        {
            case DatePreset.Yesterday:
                startLocal = today.AddDays(-1);
                endLocal = today;
                break;
            case DatePreset.Last7Days:
                startLocal = today.AddDays(-6);
                endLocal = today.AddDays(1);
                break;
            case DatePreset.Last30Days:
                startLocal = today.AddDays(-29);
                endLocal = today.AddDays(1);
                break;
            case DatePreset.All:
                return DateRange.All;
            case DatePreset.Today:
            case DatePreset.Custom:
            default:
                startLocal = today;
                endLocal = today.AddDays(1);
                break;
        }

        var startUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(startLocal, DateTimeKind.Unspecified),
            timeZone);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(
            DateTime.SpecifyKind(endLocal, DateTimeKind.Unspecified),
            timeZone);
        return new DateRange(new DateTimeOffset(startUtc), new DateTimeOffset(endUtc));
    }
}

public sealed record ResolutionOption(string Label, TimeResolution Value);

public sealed record KpiCardViewData(
    string Glyph,
    string Label,
    string Value,
    string Detail,
    Brush IconBrush,
    string AccessibleName);

public sealed record FeeMetricViewData(
    string Label,
    string Value,
    string Detail)
{
    public static FeeMetricViewData Empty(string label) => new(label, "—", "等待数据");
}

public sealed record ModelLegendViewData(
    string Model,
    string Percentage,
    string Tokens,
    Brush ColorBrush);

public sealed record RecentCallViewData(
    string Model,
    string Time,
    string Cost,
    Brush ColorBrush);

public sealed record RecentRecordViewData(
    string Time,
    string Model,
    string InputTokens,
    string CachedTokens,
    string OutputTokens,
    string Cost,
    string CacheHitRate,
    Brush ColorBrush,
    string AccessibleName);
