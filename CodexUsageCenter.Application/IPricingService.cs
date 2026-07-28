using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Application;

public sealed record ModelsDevPricingSyncResult(
    int DetectedModelCount,
    int MatchedModelCount,
    int UpdatedModelCount,
    int ManualOverrideCount,
    int RemovedLegacyPriceCount,
    DateTimeOffset AttemptedAt,
    DateTimeOffset? FetchedAt,
    bool UsedCache,
    string? Warning);

public interface IPricingService
{
    event EventHandler? PricesChanged;

    ModelsDevPricingSyncResult? LastModelsDevSync { get; }

    Task<IReadOnlyList<ModelPrice>> GetPricesAsync(
        CancellationToken cancellationToken = default);

    Task<ModelsDevPricingSyncResult> SyncModelsDevPricesAsync(
        IReadOnlyCollection<string> detectedModels,
        CancellationToken cancellationToken = default);

    Task UpsertPriceAsync(
        ModelPrice price,
        CancellationToken cancellationToken = default);

    Task DeletePriceAsync(
        string model,
        CancellationToken cancellationToken = default);

    Task<MoneyEstimate?> EstimateCostAsync(
        string model,
        TokenUsage usage,
        CancellationToken cancellationToken = default);
}
