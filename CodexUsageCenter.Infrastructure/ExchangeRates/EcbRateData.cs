using System.Collections.ObjectModel;

namespace CodexUsageCenter.Infrastructure.ExchangeRates;

internal sealed record EcbRateData(
    IReadOnlyDictionary<string, decimal> RatesFromEur,
    DateTimeOffset PublishedAt,
    DateTimeOffset FetchedAt,
    bool IsStale,
    string? Warning)
{
    public static EcbRateData Create(
        IEnumerable<KeyValuePair<string, decimal>> ratesFromEur,
        DateTimeOffset publishedAt,
        DateTimeOffset fetchedAt,
        bool isStale,
        string? warning)
    {
        Dictionary<string, decimal> normalized = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string currency, decimal rate) in ratesFromEur)
        {
            string normalizedCurrency = Settings.CurrencyCode.Normalize(currency);
            if (rate <= 0m)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(ratesFromEur),
                    rate,
                    $"The EUR/{normalizedCurrency} rate must be greater than zero.");
            }

            normalized[normalizedCurrency] = rate;
        }

        normalized["EUR"] = 1m;
        if (!normalized.ContainsKey("USD"))
        {
            throw new InvalidDataException("The ECB rate set does not contain USD.");
        }

        return new EcbRateData(
            new ReadOnlyDictionary<string, decimal>(normalized),
            publishedAt.ToUniversalTime(),
            fetchedAt.ToUniversalTime(),
            isStale,
            warning);
    }
}
