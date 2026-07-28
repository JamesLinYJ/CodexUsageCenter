using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Application;

public sealed class DashboardService : IDashboardService
{
    private readonly IUsageRepository _usageRepository;
    private readonly IPricingService _pricingService;
    private readonly IExchangeRateService _exchangeRateService;
    private readonly ISettingsService _settingsService;

    public DashboardService(
        IUsageRepository usageRepository,
        IPricingService pricingService,
        IExchangeRateService exchangeRateService,
        ISettingsService settingsService)
    {
        _usageRepository =
            usageRepository ?? throw new ArgumentNullException(nameof(usageRepository));
        _pricingService =
            pricingService ?? throw new ArgumentNullException(nameof(pricingService));
        _exchangeRateService =
            exchangeRateService ?? throw new ArgumentNullException(nameof(exchangeRateService));
        _settingsService =
            settingsService ?? throw new ArgumentNullException(nameof(settingsService));
    }

    public async Task<DashboardSnapshot> GetSnapshotAsync(
        DashboardQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var timeZone = ResolveTimeZone(query.TimeZoneId);
        var recentLimit = Math.Clamp(query.RecentLimit, 1, 50);
        var settings = await _settingsService
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);

        var pricesTask = _pricingService.GetPricesAsync(cancellationToken);
        var exchangeTask =
            settings.ExchangeRateMode == ExchangeRateMode.Auto &&
            NormalizeCurrencyCode(settings.DisplayCurrency) != "USD"
                ? GetExchangeRatesSafelyAsync(cancellationToken)
                : Task.FromResult(ExchangeRateSnapshot.NotRequired);
        var rollupsTask = _usageRepository.GetRollupsAsync(
            query.Range,
            cancellationToken);
        var recentTask = _usageRepository.GetRecentUsageEventsAsync(
            query.Range,
            recentLimit,
            cancellationToken);

        await Task.WhenAll(
            pricesTask,
            exchangeTask,
            rollupsTask,
            recentTask).ConfigureAwait(false);

        var prices = await pricesTask.ConfigureAwait(false);
        var exchangeRates = await exchangeTask.ConfigureAwait(false);
        var rollups = await rollupsTask.ConfigureAwait(false);
        var recentEvents = await recentTask.ConfigureAwait(false);
        var usdToDisplayRate = ResolveUsdToDisplayRate(settings, exchangeRates);

        var todayRange = DateRange.FromPreset(
            DatePreset.Today,
            DateTimeOffset.UtcNow,
            timeZone);
        var todayRollups = query.Range == todayRange
            ? rollups
            : await _usageRepository.GetRollupsAsync(
                todayRange,
                cancellationToken).ConfigureAwait(false);

        var summary = BuildSummary(
            rollups,
            todayRollups,
            prices,
            settings.DisplayCurrency,
            usdToDisplayRate);
        var trend = BuildTrend(
            rollups,
            query.Resolution,
            timeZone,
            prices,
            usdToDisplayRate);
        var modelShares = BuildModelShares(
            rollups,
            prices,
            usdToDisplayRate);
        var recent = BuildRecent(
            recentEvents,
            prices,
            usdToDisplayRate);

        return new DashboardSnapshot(
            summary,
            trend,
            modelShares,
            recent,
            exchangeRates,
            DateTimeOffset.UtcNow);
    }

    private async Task<ExchangeRateSnapshot> GetExchangeRatesSafelyAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await _exchangeRateService.GetSnapshotAsync(
                forceRefresh: false,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            return ExchangeRateSnapshot.Empty with
            {
                FetchedAt = DateTimeOffset.UtcNow,
                Warning = $"Exchange rates are unavailable: {exception.Message}"
            };
        }
    }

    private static DashboardSummary BuildSummary(
        IReadOnlyList<UsageRollup> rollups,
        IReadOnlyList<UsageRollup> todayRollups,
        IReadOnlyList<ModelPrice> prices,
        string currencyCode,
        decimal? usdToDisplayRate)
    {
        var aggregate = Aggregate(rollups, prices);
        var today = Aggregate(todayRollups, prices);
        decimal? averageUsd = aggregate.CostUsd is not null && aggregate.CallCount > 0
            ? aggregate.CostUsd.Value / aggregate.CallCount
            : null;

        return new DashboardSummary(
            aggregate.CallCount,
            aggregate.Tokens,
            aggregate.CostUsd,
            Convert(aggregate.CostUsd, usdToDisplayRate),
            today.CostUsd,
            Convert(today.CostUsd, usdToDisplayRate),
            averageUsd,
            Convert(averageUsd, usdToDisplayRate),
            aggregate.SavingsUsd,
            Convert(aggregate.SavingsUsd, usdToDisplayRate),
            NormalizeCurrencyCode(currencyCode),
            aggregate.Tokens.CacheHitRate);
    }

    private static IReadOnlyList<TrendPoint> BuildTrend(
        IReadOnlyList<UsageRollup> rollups,
        TimeResolution resolution,
        TimeZoneInfo timeZone,
        IReadOnlyList<ModelPrice> prices,
        decimal? usdToDisplayRate)
    {
        return rollups
            .GroupBy(rollup => GetBucketStart(
                rollup.BucketStartUtc,
                resolution,
                timeZone))
            .OrderBy(group => group.Key)
            .Select(group =>
            {
                var aggregate = Aggregate(group, prices);
                return new TrendPoint(
                    group.Key,
                    aggregate.Tokens,
                    aggregate.CostUsd,
                    Convert(aggregate.CostUsd, usdToDisplayRate),
                    aggregate.Tokens.CacheHitRate);
            })
            .ToArray();
    }

    private static IReadOnlyList<ModelShare> BuildModelShares(
        IReadOnlyList<UsageRollup> rollups,
        IReadOnlyList<ModelPrice> prices,
        decimal? usdToDisplayRate)
    {
        var totalTokens = rollups.Aggregate(
            TokenUsage.Empty,
            static (total, item) => total.Add(item.Tokens)).TotalTokens;

        return rollups
            .GroupBy(
                rollup => ModelNameNormalizer.Normalize(rollup.Model),
                StringComparer.Ordinal)
            .Select(group =>
            {
                var aggregate = Aggregate(group, prices);
                var percentage = totalTokens == 0
                    ? 0d
                    : (double)(
                        (decimal)aggregate.Tokens.TotalTokens /
                        totalTokens *
                        100m);
                return new ModelShare(
                    group.Key,
                    aggregate.Tokens,
                    aggregate.CallCount,
                    percentage,
                    aggregate.CostUsd,
                    Convert(aggregate.CostUsd, usdToDisplayRate));
            })
            .OrderByDescending(item => item.Tokens.TotalTokens)
            .ThenBy(item => item.Model, StringComparer.Ordinal)
            .ToArray();
    }

    private static IReadOnlyList<RecentUsage> BuildRecent(
        IReadOnlyList<UsageEvent> events,
        IReadOnlyList<ModelPrice> prices,
        decimal? usdToDisplayRate)
    {
        return events.Select(usageEvent =>
        {
            var estimate = PricingCalculator.Calculate(
                usageEvent.Model,
                usageEvent.Tokens,
                prices);
            return new RecentUsage(
                usageEvent.EventKey,
                usageEvent.OccurredAt,
                usageEvent.SessionId,
                usageEvent.Model,
                usageEvent.Tokens,
                estimate?.CostUsd,
                Convert(estimate?.CostUsd, usdToDisplayRate),
                usageEvent.Tokens.CacheHitRate);
        }).ToArray();
    }

    private static AggregateResult Aggregate(
        IEnumerable<UsageRollup> rollups,
        IReadOnlyList<ModelPrice> prices)
    {
        var tokens = TokenUsage.Empty;
        ulong callCount = 0;
        decimal costUsd = 0m;
        decimal savingsUsd = 0m;
        var pricesComplete = true;

        foreach (var rollup in rollups)
        {
            tokens = tokens.Add(rollup.Tokens);
            callCount = checked(callCount + rollup.CallCount);

            var estimate = PricingCalculator.Calculate(
                rollup.Model,
                rollup.Tokens,
                prices);
            if (estimate is null)
            {
                pricesComplete = false;
                continue;
            }

            costUsd = checked(costUsd + estimate.Value.CostUsd);
            savingsUsd = checked(savingsUsd + estimate.Value.SavingsUsd);
        }

        return new AggregateResult(
            tokens,
            callCount,
            pricesComplete ? costUsd : null,
            pricesComplete ? savingsUsd : null);
    }

    private static decimal? ResolveUsdToDisplayRate(
        AppSettings settings,
        ExchangeRateSnapshot snapshot)
    {
        var currencyCode = NormalizeCurrencyCode(settings.DisplayCurrency);
        if (currencyCode == "USD")
        {
            return 1m;
        }

        if (settings.ExchangeRateMode == ExchangeRateMode.Manual)
        {
            return settings.ManualUsdRate > 0m
                ? settings.ManualUsdRate
                : null;
        }

        return snapshot.TryGetUsdToCurrencyRate(currencyCode, out var rate)
            ? rate
            : null;
    }

    private static decimal? Convert(decimal? amountUsd, decimal? rate) =>
        amountUsd is not null && rate is not null
            ? checked(amountUsd.Value * rate.Value)
            : null;

    private static string NormalizeCurrencyCode(string? currencyCode) =>
        string.IsNullOrWhiteSpace(currencyCode)
            ? "USD"
            : currencyCode.Trim().ToUpperInvariant();

    private static TimeZoneInfo ResolveTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
        {
            return TimeZoneInfo.Local;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.Local;
        }
        catch (InvalidTimeZoneException)
        {
            return TimeZoneInfo.Local;
        }
    }

    private static DateTimeOffset GetBucketStart(
        DateTimeOffset utcTimestamp,
        TimeResolution resolution,
        TimeZoneInfo timeZone)
    {
        var local = TimeZoneInfo.ConvertTime(utcTimestamp, timeZone);
        var localStart = resolution switch
        {
            TimeResolution.Hour => new DateTime(
                local.Year,
                local.Month,
                local.Day,
                local.Hour,
                0,
                0,
                DateTimeKind.Unspecified),
            TimeResolution.Day => local.Date,
            TimeResolution.Week => local.Date.AddDays(
                -(((int)local.DayOfWeek + 6) % 7)),
            TimeResolution.Month => new DateTime(
                local.Year,
                local.Month,
                1,
                0,
                0,
                0,
                DateTimeKind.Unspecified),
            _ => throw new ArgumentOutOfRangeException(nameof(resolution))
        };

        localStart = DateTime.SpecifyKind(localStart, DateTimeKind.Unspecified);
        return new DateTimeOffset(
            localStart,
            timeZone.GetUtcOffset(localStart));
    }

    private readonly record struct AggregateResult(
        TokenUsage Tokens,
        ulong CallCount,
        decimal? CostUsd,
        decimal? SavingsUsd);
}
