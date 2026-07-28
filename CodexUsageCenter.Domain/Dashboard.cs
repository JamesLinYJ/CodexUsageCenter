namespace CodexUsageCenter.Domain;

public sealed record DashboardQuery(
    DateRange Range,
    TimeResolution Resolution,
    string TimeZoneId,
    int RecentLimit = 5);

public sealed record DashboardSummary(
    ulong CallCount,
    TokenUsage Tokens,
    decimal? EstimatedCostUsd,
    decimal? EstimatedCostDisplay,
    decimal? TodayCostUsd,
    decimal? TodayCostDisplay,
    decimal? AverageCostUsd,
    decimal? AverageCostDisplay,
    decimal? SavingsUsd,
    decimal? SavingsDisplay,
    string CurrencyCode,
    double? CacheHitRate);

public sealed record TrendPoint(
    DateTimeOffset BucketStart,
    TokenUsage Tokens,
    decimal? CostUsd,
    decimal? CostDisplay,
    double? CacheHitRate);

public sealed record ModelShare(
    string Model,
    TokenUsage Tokens,
    ulong CallCount,
    double Percentage,
    decimal? CostUsd,
    decimal? CostDisplay);

public sealed record RecentUsage(
    string EventKey,
    DateTimeOffset OccurredAt,
    string SessionId,
    string Model,
    TokenUsage Tokens,
    decimal? CostUsd,
    decimal? CostDisplay,
    double? CacheHitRate);

public sealed record DashboardSnapshot(
    DashboardSummary Summary,
    IReadOnlyList<TrendPoint> Trend,
    IReadOnlyList<ModelShare> ModelShares,
    IReadOnlyList<RecentUsage> Recent,
    ExchangeRateSnapshot ExchangeRates,
    DateTimeOffset GeneratedAt);
