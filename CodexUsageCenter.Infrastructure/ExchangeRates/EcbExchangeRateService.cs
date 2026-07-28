using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Infrastructure.ExchangeRates;

/// <summary>
/// Retrieves the ECB daily reference-rate feed. ECB values are quoted from EUR;
/// USD conversions therefore use target-per-EUR divided by USD-per-EUR.
/// </summary>
public sealed class EcbExchangeRateService : IExchangeRateService, IDisposable
{
    public static readonly Uri DailyRatesUri =
        new("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml");

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
    private static readonly JsonSerializerOptions SerializerOptions =
        new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly HttpClient _httpClient;
    private readonly bool _ownsHttpClient;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly TimeProvider _timeProvider;
    private EcbRateData? _memoryCache;
    private bool _disposed;

    public EcbExchangeRateService(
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

    public async Task<ExchangeRateSnapshot> GetSnapshotAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        EcbRateData data =
            await GetRateDataAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        return new ExchangeRateSnapshot(
            data.RatesFromEur,
            data.PublishedAt,
            data.FetchedAt,
            data.IsStale,
            data.Warning);
    }

    internal async ValueTask<EcbRateData> GetRateDataAsync(
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _refreshGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            EcbRateData? cached = _memoryCache ??
                                  await LoadCacheAsync(cancellationToken).ConfigureAwait(false);
            _memoryCache = cached;

            DateTimeOffset now = _timeProvider.GetUtcNow();
            if (!forceRefresh &&
                cached is not null &&
                now - cached.FetchedAt <= CacheLifetime)
            {
                return cached with { IsStale = false, Warning = null };
            }

            try
            {
                EcbRateData fresh = await FetchAsync(now, cancellationToken).ConfigureAwait(false);
                await SaveCacheAsync(fresh, cancellationToken).ConfigureAwait(false);
                _memoryCache = fresh;
                return fresh;
            }
            catch (Exception exception) when (
                !cancellationToken.IsCancellationRequested &&
                exception is HttpRequestException or TaskCanceledException or
                    InvalidDataException or IOException or XmlException)
            {
                if (cached is null)
                {
                    throw new ExchangeRateUnavailableException(
                        "ECB exchange rates are unavailable and no cached rate set exists.",
                        exception);
                }

                EcbRateData fallback = cached with
                {
                    IsStale = true,
                    Warning =
                        $"ECB refresh failed; cached rates from " +
                        $"{cached.FetchedAt.ToLocalTime():g} are in use. {exception.Message}",
                };
                _memoryCache = fallback;
                return fallback;
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    public async Task<decimal> ConvertFromUsdAsync(
        decimal amountUsd,
        string currencyCode,
        bool forceRefresh = false,
        CancellationToken cancellationToken = default)
    {
        string targetCurrency = Settings.CurrencyCode.Normalize(currencyCode);
        if (targetCurrency == "USD")
        {
            return amountUsd;
        }

        EcbRateData rates =
            await GetRateDataAsync(forceRefresh, cancellationToken).ConfigureAwait(false);
        if (!rates.RatesFromEur.TryGetValue("USD", out decimal usdFromEur) ||
            usdFromEur <= 0m)
        {
            throw new ExchangeRateUnavailableException(
                "The ECB rate set does not contain a valid USD rate.");
        }

        if (!rates.RatesFromEur.TryGetValue(targetCurrency, out decimal targetFromEur))
        {
            throw new NotSupportedException(
                $"Currency '{targetCurrency}' is not present in the current ECB rate set.");
        }

        return checked(amountUsd * targetFromEur / usdFromEur);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _refreshGate.Dispose();
        if (_ownsHttpClient)
        {
            _httpClient.Dispose();
        }

        _disposed = true;
    }

    private async ValueTask<EcbRateData> FetchAsync(
        DateTimeOffset fetchedAt,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        using HttpRequestMessage request = new(HttpMethod.Get, DailyRatesUri);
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
                $"ECB returned HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).",
                null,
                response.StatusCode);
        }

        await using Stream responseStream =
            await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
        XDocument document =
            await XDocument.LoadAsync(responseStream, LoadOptions.None, timeout.Token)
                .ConfigureAwait(false);

        XElement datedCube = document
                                 .Descendants()
                                 .FirstOrDefault(
                                     static element =>
                                         element.Name.LocalName == "Cube" &&
                                         element.Attribute("time") is not null)
                             ?? throw new InvalidDataException(
                                 "The ECB response does not contain a dated rate set.");

        string publishedText =
            datedCube.Attribute("time")?.Value ??
            throw new InvalidDataException("The ECB response has no publication date.");
        if (!DateOnly.TryParseExact(
                publishedText,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out DateOnly publishedDate))
        {
            throw new InvalidDataException(
                $"The ECB publication date '{publishedText}' is invalid.");
        }

        Dictionary<string, decimal> rates = new(StringComparer.OrdinalIgnoreCase)
        {
            ["EUR"] = 1m,
        };
        foreach (XElement cube in datedCube.Descendants()
                     .Where(static element => element.Name.LocalName == "Cube"))
        {
            string? currency = cube.Attribute("currency")?.Value;
            string? rateText = cube.Attribute("rate")?.Value;
            if (string.IsNullOrWhiteSpace(currency) || string.IsNullOrWhiteSpace(rateText))
            {
                continue;
            }

            if (!decimal.TryParse(
                    rateText,
                    NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,
                    out decimal rate) ||
                rate <= 0m)
            {
                throw new InvalidDataException(
                    $"The ECB rate '{rateText}' for '{currency}' is invalid.");
            }

            rates[Settings.CurrencyCode.Normalize(currency)] = rate;
        }

        DateTimeOffset publishedAt = new(
            publishedDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        return EcbRateData.Create(
            rates,
            publishedAt,
            fetchedAt,
            isStale: false,
            warning: null);
    }

    private async ValueTask<EcbRateData?> LoadCacheAsync(CancellationToken cancellationToken)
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
            if (document is null)
            {
                return null;
            }

            return EcbRateData.Create(
                document.RatesFromEur,
                document.PublishedAt,
                document.FetchedAt,
                isStale: _timeProvider.GetUtcNow() - document.FetchedAt > CacheLifetime,
                warning: null);
        }
        catch (Exception exception) when (
            exception is JsonException or IOException or UnauthorizedAccessException or
                ArgumentException)
        {
            return null;
        }
    }

    private async ValueTask SaveCacheAsync(
        EcbRateData data,
        CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(CachePath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("The exchange-rate cache path has no parent.");
        }

        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(
            directory,
            $"{Path.GetFileName(CachePath)}.{Guid.NewGuid():N}.tmp");

        try
        {
            CacheDocument document = new(
                new Dictionary<string, decimal>(
                    data.RatesFromEur,
                    StringComparer.OrdinalIgnoreCase),
                data.PublishedAt,
                data.FetchedAt);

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
        return Path.Combine(localAppData, "CodexUsageCenter", "ecb-rates-cache.json");
    }

    private sealed record CacheDocument(
        Dictionary<string, decimal> RatesFromEur,
        DateTimeOffset PublishedAt,
        DateTimeOffset FetchedAt);
}
