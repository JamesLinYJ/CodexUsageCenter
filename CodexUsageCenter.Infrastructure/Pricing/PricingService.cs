using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Infrastructure.Pricing;

/// <summary>
/// Stores the current model price book and calculates estimates on demand.
/// Event rows never store a derived price, so editing this book revalues all
/// historical usage the next time it is queried.
/// </summary>
public sealed class PricingService : IPricingService, IDisposable
{
    private const string ManualSource = "manual";
    private const string ModelsDevSource = "models.dev";
    private const string LegacyExampleSource = "example";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly JsonPriceBookStore _store;
    private readonly ModelsDevPricingClient _modelsDevClient;
    private Dictionary<string, ModelPrice>? _prices;
    private Dictionary<string, string> _priceSources =
        new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _sourceModelIds =
        new(StringComparer.OrdinalIgnoreCase);
    private volatile HashSet<string> _editableExampleModels =
        new(StringComparer.OrdinalIgnoreCase);
    private volatile ModelsDevPricingSyncResult? _lastModelsDevSync;
    private bool _disposed;

    public PricingService(
        string? priceBookPath = null,
        string? modelsDevCachePath = null,
        HttpClient? modelsDevHttpClient = null,
        TimeProvider? timeProvider = null)
    {
        _store = new JsonPriceBookStore(priceBookPath);
        _modelsDevClient = new ModelsDevPricingClient(
            modelsDevHttpClient,
            modelsDevCachePath,
            timeProvider);
    }

    public event EventHandler? PricesChanged;

    public const string ExamplePricesNotice =
        "Legacy example prices are replaced by models.dev data after startup sync.";

    public string PriceBookPath => _store.Path;

    public ModelsDevPricingSyncResult? LastModelsDevSync => _lastModelsDevSync;

    public bool IsEditableExample(string model)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _editableExampleModels.Contains(NormalizeLookupModel(model));
    }

    public async Task<IReadOnlyList<ModelPrice>> GetPricesAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, ModelPrice> prices =
                await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            return prices.Values
                .OrderBy(static price => price.Model, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<ModelsDevPricingSyncResult> SyncModelsDevPricesAsync(
        IReadOnlyCollection<string> detectedModels,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(detectedModels);
        ObjectDisposedException.ThrowIf(_disposed, this);

        string[] normalizedModels = detectedModels
            .Select(ModelNameNormalizer.Normalize)
            .Where(static model =>
                !string.Equals(model, "unknown", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static model => model, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        HashSet<string> detected =
            normalizedModels.ToHashSet(StringComparer.OrdinalIgnoreCase);
        ModelsDevCatalogSnapshot catalog =
            await _modelsDevClient.GetPricesAsync(
                    normalizedModels,
                    cancellationToken)
                .ConfigureAwait(false);

        int updatedCount = 0;
        int manualOverrideCount = 0;
        int removedLegacyCount = 0;
        bool changed = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, ModelPrice> current =
                await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            Dictionary<string, ModelPrice> updated =
                new(current, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> updatedSources =
                new(_priceSources, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> updatedSourceIds =
                new(_sourceModelIds, StringComparer.OrdinalIgnoreCase);
            HashSet<string> updatedExamples =
                new(_editableExampleModels, StringComparer.OrdinalIgnoreCase);

            if (catalog.CatalogAvailable)
            {
                foreach (string key in updatedSources
                             .Where(static pair =>
                                 string.Equals(
                                     pair.Value,
                                     LegacyExampleSource,
                                     StringComparison.OrdinalIgnoreCase))
                             .Select(static pair => pair.Key)
                             .ToArray())
                {
                    changed |= updated.Remove(key);
                    updatedSources.Remove(key);
                    updatedSourceIds.Remove(key);
                    updatedExamples.Remove(key);
                    removedLegacyCount++;
                }

                foreach (string key in updatedSources
                             .Where(pair =>
                                 string.Equals(
                                     pair.Value,
                                     ModelsDevSource,
                                     StringComparison.OrdinalIgnoreCase) &&
                                 (!detected.Contains(pair.Key) ||
                                  !catalog.Prices.ContainsKey(pair.Key)))
                             .Select(static pair => pair.Key)
                             .ToArray())
                {
                    changed |= updated.Remove(key);
                    updatedSources.Remove(key);
                    updatedSourceIds.Remove(key);
                    updatedExamples.Remove(key);
                }

                foreach ((string key, ModelsDevPrice remotePrice) in catalog.Prices)
                {
                    if (updatedSources.TryGetValue(key, out string? source) &&
                        string.Equals(
                            source,
                            ManualSource,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        manualOverrideCount++;
                        continue;
                    }

                    ModelPrice modelPrice = NormalizeAndValidate(
                        new ModelPrice(
                            key,
                            remotePrice.InputUsdPerMillion,
                            remotePrice.CachedInputUsdPerMillion,
                            remotePrice.CacheWriteUsdPerMillion,
                            remotePrice.OutputUsdPerMillion,
                            remotePrice.UpdatedAt));
                    bool rowChanged =
                        !updated.TryGetValue(key, out ModelPrice? existing) ||
                        !HasSamePrices(existing, modelPrice) ||
                        !updatedSources.TryGetValue(key, out string? existingSource) ||
                        !string.Equals(
                            existingSource,
                            ModelsDevSource,
                            StringComparison.OrdinalIgnoreCase) ||
                        !updatedSourceIds.TryGetValue(key, out string? existingSourceId) ||
                        !string.Equals(
                            existingSourceId,
                            remotePrice.SourceModelId,
                            StringComparison.OrdinalIgnoreCase);

                    updated[key] = modelPrice;
                    updatedSources[key] = ModelsDevSource;
                    updatedSourceIds[key] = remotePrice.SourceModelId;
                    updatedExamples.Remove(key);
                    if (rowChanged)
                    {
                        updatedCount++;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                await _store.SaveAsync(
                        ToRows(updated, updatedSources, updatedSourceIds),
                        cancellationToken)
                    .ConfigureAwait(false);
                _prices = updated;
                _priceSources = updatedSources;
                _sourceModelIds = updatedSourceIds;
                _editableExampleModels = updatedExamples;
            }
        }
        finally
        {
            _gate.Release();
        }

        int unmatchedCount = Math.Max(
            normalizedModels.Length - catalog.Prices.Count,
            0);
        string? warning = catalog.Warning;
        if (catalog.CatalogAvailable && unmatchedCount > 0)
        {
            string unmatchedWarning =
                $"{unmatchedCount} detected model(s) have no first-party OpenAI " +
                "price row in models.dev.";
            warning = string.IsNullOrWhiteSpace(warning)
                ? unmatchedWarning
                : $"{warning} {unmatchedWarning}";
        }

        ModelsDevPricingSyncResult result = new(
            normalizedModels.Length,
            catalog.Prices.Count,
            updatedCount,
            manualOverrideCount,
            removedLegacyCount,
            catalog.AttemptedAt,
            catalog.FetchedAt,
            catalog.UsedCache,
            warning);
        _lastModelsDevSync = result;

        PricesChanged?.Invoke(this, EventArgs.Empty);

        return result;
    }

    public async Task UpsertPriceAsync(
        ModelPrice price,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(price);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ModelPrice normalized = NormalizeAndValidate(price);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, ModelPrice> current =
                await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            string key = ModelNameNormalizer.Normalize(normalized.Model);
            bool unchanged =
                current.TryGetValue(key, out ModelPrice? existing) &&
                HasSamePrices(existing, normalized);
            Dictionary<string, ModelPrice> updated =
                new(current, StringComparer.OrdinalIgnoreCase);
            updated[key] = unchanged ? existing! : normalized;
            Dictionary<string, string> updatedSources =
                new(_priceSources, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> updatedSourceIds =
                new(_sourceModelIds, StringComparer.OrdinalIgnoreCase);
            HashSet<string> updatedExamples =
                new(_editableExampleModels, StringComparer.OrdinalIgnoreCase);
            if (!unchanged)
            {
                updatedSources[key] = ManualSource;
                updatedSourceIds.Remove(key);
                updatedExamples.Remove(key);
            }

            await _store.SaveAsync(
                    ToRows(updated, updatedSources, updatedSourceIds),
                    cancellationToken)
                .ConfigureAwait(false);
            _priceSources = updatedSources;
            _sourceModelIds = updatedSourceIds;
            _editableExampleModels = updatedExamples;
            _prices = updated;
        }
        finally
        {
            _gate.Release();
        }

        PricesChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task DeletePriceAsync(
        string model,
        CancellationToken cancellationToken = default)
    {
        string normalizedModel = NormalizeLookupModel(model);
        ObjectDisposedException.ThrowIf(_disposed, this);
        bool changed = false;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, ModelPrice> current =
                await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            if (!current.ContainsKey(normalizedModel))
            {
                return;
            }

            Dictionary<string, ModelPrice> updated =
                new(current, StringComparer.OrdinalIgnoreCase);
            changed = updated.Remove(normalizedModel);
            Dictionary<string, string> updatedSources =
                new(_priceSources, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> updatedSourceIds =
                new(_sourceModelIds, StringComparer.OrdinalIgnoreCase);
            updatedSources.Remove(normalizedModel);
            updatedSourceIds.Remove(normalizedModel);
            HashSet<string> updatedExamples =
                new(_editableExampleModels, StringComparer.OrdinalIgnoreCase);
            updatedExamples.Remove(normalizedModel);
            await _store.SaveAsync(
                    ToRows(updated, updatedSources, updatedSourceIds),
                    cancellationToken)
                .ConfigureAwait(false);
            _priceSources = updatedSources;
            _sourceModelIds = updatedSourceIds;
            _editableExampleModels = updatedExamples;
            _prices = updated;
        }
        finally
        {
            _gate.Release();
        }

        if (changed)
        {
            PricesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task<MoneyEstimate?> EstimateCostAsync(
        string model,
        TokenUsage usage,
        CancellationToken cancellationToken = default)
    {
        string normalizedModel = NormalizeLookupModel(model);
        ObjectDisposedException.ThrowIf(_disposed, this);
        ModelPrice? price;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Dictionary<string, ModelPrice> prices =
                await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            prices.TryGetValue(normalizedModel, out price);
        }
        finally
        {
            _gate.Release();
        }

        return price is null ? null : Estimate(price, usage);
    }

    public static MoneyEstimate Estimate(ModelPrice price, TokenUsage usage)
    {
        ArgumentNullException.ThrowIfNull(price);
        ArgumentNullException.ThrowIfNull(usage);
        return PricingCalculator.Calculate(usage, NormalizeAndValidate(price)) ??
               throw new InvalidOperationException(
                   "A validated model price unexpectedly produced no estimate.");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _modelsDevClient.Dispose();
        _gate.Dispose();
        _disposed = true;
    }

    private async ValueTask<Dictionary<string, ModelPrice>> EnsureLoadedAsync(
        CancellationToken cancellationToken)
    {
        if (_prices is not null)
        {
            return _prices;
        }

        bool priceBookExists = _store.Exists;
        IReadOnlyList<JsonPriceBookStore.PriceRow> rows =
            await _store.LoadAsync(cancellationToken).ConfigureAwait(false);

        if (!priceBookExists)
        {
            rows = [];
            await _store.SaveAsync(rows, cancellationToken).ConfigureAwait(false);
        }

        Dictionary<string, ModelPrice> loaded = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> sources = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> sourceModelIds =
            new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> editableExamples = new(StringComparer.OrdinalIgnoreCase);
        foreach (JsonPriceBookStore.PriceRow row in rows)
        {
            ModelPrice price = NormalizeAndValidate(FromRow(row));
            string key = ModelNameNormalizer.Normalize(price.Model);
            loaded[key] = price;
            string source = string.IsNullOrWhiteSpace(row.Source)
                ? row.IsEditableExample
                    ? LegacyExampleSource
                    : ManualSource
                : row.Source.Trim();
            sources[key] = source;
            if (!string.IsNullOrWhiteSpace(row.SourceModelId))
            {
                sourceModelIds[key] = row.SourceModelId.Trim();
            }

            if (row.IsEditableExample)
            {
                editableExamples.Add(key);
            }
        }

        _editableExampleModels = editableExamples;
        _priceSources = sources;
        _sourceModelIds = sourceModelIds;
        _prices = loaded;
        return loaded;
    }

    private static ModelPrice NormalizeAndValidate(ModelPrice price)
    {
        string model = NormalizeModel(price.Model);
        ValidatePrice(price.InputUsdPerMillion, nameof(price.InputUsdPerMillion));
        ValidatePrice(
            price.CachedInputUsdPerMillion,
            nameof(price.CachedInputUsdPerMillion));
        ValidatePrice(
            price.CacheWriteUsdPerMillion,
            nameof(price.CacheWriteUsdPerMillion));
        ValidatePrice(price.OutputUsdPerMillion, nameof(price.OutputUsdPerMillion));

        DateTimeOffset updatedAt = price.UpdatedAt == default
            ? DateTimeOffset.UtcNow
            : price.UpdatedAt.ToUniversalTime();
        return price with { Model = model, UpdatedAt = updatedAt };
    }

    private static void ValidatePrice(decimal value, string parameterName)
    {
        if (value < 0m)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                "Per-million token prices cannot be negative.");
        }
    }

    private static string NormalizeModel(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return model.Trim();
    }

    private static string NormalizeLookupModel(string model)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        return ModelNameNormalizer.Normalize(model);
    }

    private static bool HasSamePrices(ModelPrice left, ModelPrice right) =>
        string.Equals(
            ModelNameNormalizer.Normalize(left.Model),
            ModelNameNormalizer.Normalize(right.Model),
            StringComparison.OrdinalIgnoreCase) &&
        left.InputUsdPerMillion == right.InputUsdPerMillion &&
        left.CachedInputUsdPerMillion == right.CachedInputUsdPerMillion &&
        left.CacheWriteUsdPerMillion == right.CacheWriteUsdPerMillion &&
        left.OutputUsdPerMillion == right.OutputUsdPerMillion;

    private IReadOnlyList<JsonPriceBookStore.PriceRow> ToRows(
        IReadOnlyDictionary<string, ModelPrice> prices,
        IReadOnlyDictionary<string, string> sources,
        IReadOnlyDictionary<string, string> sourceModelIds) =>
        prices.Select(
                pair => ToRow(
                    pair.Value,
                    string.Equals(
                        sources.GetValueOrDefault(pair.Key),
                        LegacyExampleSource,
                        StringComparison.OrdinalIgnoreCase),
                    sources.GetValueOrDefault(pair.Key) ?? ManualSource,
                    sourceModelIds.GetValueOrDefault(pair.Key)))
            .ToArray();

    private static JsonPriceBookStore.PriceRow ToRow(
        ModelPrice price,
        bool isEditableExample,
        string source,
        string? sourceModelId) =>
        new(
            price.Model,
            price.InputUsdPerMillion,
            price.CachedInputUsdPerMillion,
            price.CacheWriteUsdPerMillion,
            price.OutputUsdPerMillion,
            price.UpdatedAt.ToUniversalTime(),
            isEditableExample,
            source,
            sourceModelId);

    private static ModelPrice FromRow(JsonPriceBookStore.PriceRow row) =>
        new(
            row.Model,
            row.InputUsdPerMillion,
            row.CachedInputUsdPerMillion,
            row.CacheWriteUsdPerMillion,
            row.OutputUsdPerMillion,
            row.UpdatedAt);

}
