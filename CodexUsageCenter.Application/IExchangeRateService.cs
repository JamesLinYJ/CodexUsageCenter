using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Application;

public interface IExchangeRateService
{
    Task<ExchangeRateSnapshot> GetSnapshotAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);

    Task<decimal> ConvertFromUsdAsync(
        decimal amountUsd,
        string currencyCode,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default);
}
