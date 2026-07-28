namespace CodexUsageCenter.Domain;

public enum ExchangeRateMode
{
    Auto,
    Manual
}

public enum AppThemeMode
{
    System,
    Light,
    Dark
}

public sealed record AppSettings(
    string CodexDataPath,
    string DisplayCurrency,
    ExchangeRateMode ExchangeRateMode,
    decimal ManualUsdRate,
    AppThemeMode ThemeMode,
    double GlassOpacity,
    bool AutoSync)
{
    public static AppSettings CreateDefault(string codexDataPath) =>
        new(
            codexDataPath,
            "USD",
            ExchangeRateMode.Auto,
            1m,
            AppThemeMode.System,
            0.42d,
            true);
}

public sealed record ExchangeRateSnapshot(
    IReadOnlyDictionary<string, decimal> RatesFromEur,
    DateTimeOffset PublishedAt,
    DateTimeOffset FetchedAt,
    bool IsStale,
    string? Warning)
{
    public static ExchangeRateSnapshot NotRequired { get; } =
        new(
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                ["EUR"] = 1m,
                ["USD"] = 1m
            },
            DateTimeOffset.MinValue,
            DateTimeOffset.MinValue,
            false,
            null);

    public static ExchangeRateSnapshot Empty { get; } =
        new(
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                ["EUR"] = 1m
            },
            DateTimeOffset.MinValue,
            DateTimeOffset.MinValue,
            true,
            "No exchange-rate data has been loaded.");

    public bool TryGetUsdToCurrencyRate(
        string currencyCode,
        out decimal usdToCurrencyRate)
    {
        usdToCurrencyRate = 0m;

        if (string.Equals(currencyCode, "USD", StringComparison.OrdinalIgnoreCase))
        {
            usdToCurrencyRate = 1m;
            return true;
        }

        if (!RatesFromEur.TryGetValue("USD", out var usdPerEur) ||
            usdPerEur <= 0m)
        {
            return false;
        }

        if (!RatesFromEur.TryGetValue(currencyCode, out var currencyPerEur) ||
            currencyPerEur <= 0m)
        {
            return false;
        }

        usdToCurrencyRate = checked(currencyPerEur / usdPerEur);
        return true;
    }
}
