using System.Net;
using System.Text.Json;
using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Infrastructure.Pricing;

/// <summary>
/// Reads the first-party OpenAI model price rows from models.dev. The public
/// endpoint is a complete catalog, but only requested model rows are retained
/// in memory or written to the local fallback cache.
/// </summary>
internal sealed class ModelsDevPricingClient : IDisposable
{
    public static readonly Uri CatalogUri = new("https://models.dev/api.json");

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly TimeProvider _timeProvider;
    private bool _disposed;

    public ModelsDevPricingClient(
        HttpClient? httpClient = null,
        string? cachePath = null,
        TimeProvider? timeProvider = null)
    {
        _httpClient = httpClient ?? CreateHttpClient();
        _ownsHttpClient = httpClient is null;
        _timeProvider = timeProvider ?? TimeProvider.System;
        CachePath = Path.GetFullPath(cachePath ?? GetDefaultCachePath());
    }

    public string CachePath { get; }

    public async Task<ModelsDevCatalogSnapshot> GetPricesAsync(
        IReadOnlyCollection<string> requestedModels,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requestedModels);
        ObjectDisposedException.ThrowIf(_disposed, this);

        string[] normalizedModels = requestedModels
            .Select(ModelNameNormalizer.Normalize)
            .Where(static model =>
                !string.Equals(model, "unknown", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static model => model, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        DateTimeOffset attemptedAt = _timeProvider.GetUtcNow();

        if (normalizedModels.Length == 0)
        {
            return new ModelsDevCatalogSnapshot(
                new Dictionary<string, ModelsDevPrice>(
                    StringComparer.OrdinalIgnoreCase),
                CatalogAvailable: true,
                AttemptedAt: attemptedAt,
                FetchedAt: null,
                UsedCache: false,
                Warning: null);
        }

        try
        {
            IReadOnlyDictionary<string, ModelsDevPrice> prices =
                await FetchAsync(
                        normalizedModels,
                        attemptedAt,
                        cancellationToken)
                    .ConfigureAwait(false);
            await SaveCacheAsync(
                    prices.Values,
                    attemptedAt,
                    cancellationToken)
                .ConfigureAwait(false);
            return new ModelsDevCatalogSnapshot(
                prices,
                CatalogAvailable: true,
                AttemptedAt: attemptedAt,
                FetchedAt: attemptedAt,
                UsedCache: false,
                Warning: null);
        }
        catch (Exception exception) when (
            !cancellationToken.IsCancellationRequested &&
            exception is HttpRequestException or IOException or JsonException or
                InvalidDataException or OperationCanceledException)
        {
            CacheDocument? cache =
                await LoadCacheAsync(cancellationToken).ConfigureAwait(false);
            if (cache is not null)
            {
                var requested = normalizedModels.ToHashSet(
                    StringComparer.OrdinalIgnoreCase);
                Dictionary<string, ModelsDevPrice> cachedPrices = cache.Models
                    .Where(price => requested.Contains(
                        ModelNameNormalizer.Normalize(price.Model)))
                    .ToDictionary(
                        price => ModelNameNormalizer.Normalize(price.Model),
                        static price => price,
                        StringComparer.OrdinalIgnoreCase);
                return new ModelsDevCatalogSnapshot(
                    cachedPrices,
                    CatalogAvailable: true,
                    AttemptedAt: attemptedAt,
                    FetchedAt: cache.FetchedAt,
                    UsedCache: true,
                    Warning:
                    $"models.dev refresh failed; cached prices from " +
                    $"{cache.FetchedAt.ToLocalTime():g} are in use. " +
                    exception.Message);
            }

            return new ModelsDevCatalogSnapshot(
                new Dictionary<string, ModelsDevPrice>(
                    StringComparer.OrdinalIgnoreCase),
                CatalogAvailable: false,
                AttemptedAt: attemptedAt,
                FetchedAt: null,
                UsedCache: false,
                Warning:
                "models.dev is unavailable and no cached model prices exist. " +
                exception.Message);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        _disposed = true;
    }

    private async Task<IReadOnlyDictionary<string, ModelsDevPrice>> FetchAsync(
        IReadOnlyCollection<string> requestedModels,
        DateTimeOffset fetchedAt,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        using HttpRequestMessage request = new(HttpMethod.Get, CatalogUri);
        request.Headers.UserAgent.ParseAdd("CodexUsageCenter/1.0");
        using HttpResponseMessage response =
            await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeout.Token)
                .ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
        {
            throw new HttpRequestException(
                $"models.dev returned HTTP {(int)response.StatusCode} " +
                $"({response.ReasonPhrase}).",
                null,
                response.StatusCode);
        }

        await using Stream stream =
            await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        using JsonDocument document =
            await JsonDocument.ParseAsync(
                    stream,
                    new JsonDocumentOptions { MaxDepth = 32 },
                    timeout.Token)
                .ConfigureAwait(false);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("openai", out JsonElement provider) ||
            provider.ValueKind != JsonValueKind.Object ||
            !provider.TryGetProperty("models", out JsonElement models) ||
            models.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "The models.dev response has no openai.models catalog.");
        }

        Dictionary<string, ModelsDevPrice> prices =
            new(StringComparer.OrdinalIgnoreCase);
        foreach (string requestedModel in requestedModels)
        {
            if (!models.TryGetProperty(requestedModel, out JsonElement model) ||
                model.ValueKind != JsonValueKind.Object ||
                !model.TryGetProperty("cost", out JsonElement cost) ||
                cost.ValueKind != JsonValueKind.Object ||
                !TryReadPrice(cost, "input", out decimal input) ||
                !TryReadPrice(cost, "output", out decimal output))
            {
                continue;
            }

            decimal cacheRead = TryReadPrice(cost, "cache_read", out decimal read)
                ? read
                : input;
            decimal cacheWrite = TryReadPrice(cost, "cache_write", out decimal write)
                ? write
                : input;
            prices[requestedModel] = new ModelsDevPrice(
                requestedModel,
                input,
                cacheRead,
                cacheWrite,
                output,
                fetchedAt,
                $"openai/{requestedModel}");
        }

        return prices;
    }

    private async Task<CacheDocument?> LoadCacheAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(CachePath))
        {
            return null;
        }

        try
        {
            await using FileStream stream = new(
                CachePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                useAsync: true);
            CacheDocument? document =
                await JsonSerializer.DeserializeAsync<CacheDocument>(
                        stream,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
            return document is { SchemaVersion: 1, Models: not null }
                ? document
                : null;
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException or
                ArgumentException)
        {
            return null;
        }
    }

    private async Task SaveCacheAsync(
        IEnumerable<ModelsDevPrice> prices,
        DateTimeOffset fetchedAt,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(CachePath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException(
                "The models.dev cache path has no parent directory.");
        }

        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(
            directory,
            $"{Path.GetFileName(CachePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            CacheDocument document = new(
                1,
                fetchedAt,
                prices.OrderBy(
                        static price => price.Model,
                        StringComparer.OrdinalIgnoreCase)
                    .ToArray());
            await using (FileStream stream = new(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 4096,
                             useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                        stream,
                        document,
                        SerializerOptions,
                        cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporaryPath, CachePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static bool TryReadPrice(
        JsonElement cost,
        string propertyName,
        out decimal value)
    {
        value = default;
        return cost.TryGetProperty(propertyName, out JsonElement element) &&
               element.ValueKind == JsonValueKind.Number &&
               element.TryGetDecimal(out value) &&
               value >= 0m;
    }

    private static HttpClient CreateHttpClient()
    {
        SocketsHttpHandler handler = new()
        {
            AutomaticDecompression =
                DecompressionMethods.GZip | DecompressionMethods.Deflate,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        };
        return new HttpClient(handler, disposeHandler: true);
    }

    private static string GetDefaultCachePath()
    {
        string localAppData =
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(
            localAppData,
            "CodexUsageCenter",
            "models-dev-prices-cache.json");
    }

    private sealed record CacheDocument(
        int SchemaVersion,
        DateTimeOffset FetchedAt,
        IReadOnlyList<ModelsDevPrice> Models);
}

internal sealed record ModelsDevPrice(
    string Model,
    decimal InputUsdPerMillion,
    decimal CachedInputUsdPerMillion,
    decimal CacheWriteUsdPerMillion,
    decimal OutputUsdPerMillion,
    DateTimeOffset UpdatedAt,
    string SourceModelId);

internal sealed record ModelsDevCatalogSnapshot(
    IReadOnlyDictionary<string, ModelsDevPrice> Prices,
    bool CatalogAvailable,
    DateTimeOffset AttemptedAt,
    DateTimeOffset? FetchedAt,
    bool UsedCache,
    string? Warning);
