using CodexUsageCenter.Infrastructure.Pricing;

namespace CodexUsageCenter.Tests;

public sealed class ModelsDevPricingClientTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 7, 29, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Fetch_StoresOnlyRequestedRowsAndFallsBackMissingCachePricesToInput()
    {
        using var directory = new TestDirectory();
        string cachePath = directory.File("models-dev.json");
        var handler = new QueueHttpMessageHandler();
        handler.EnqueueJson(CatalogJson);
        using var httpClient = new HttpClient(handler);
        using var client = new ModelsDevPricingClient(
            httpClient,
            cachePath,
            new MutableTimeProvider(Now));

        ModelsDevCatalogSnapshot snapshot =
            await client.GetPricesAsync(["models/GPT-5.3-CODEX-20260729"]);

        ModelsDevPrice price = Assert.Single(snapshot.Prices).Value;
        Assert.Equal("gpt-5.3-codex", price.Model);
        Assert.Equal(1.75m, price.InputUsdPerMillion);
        Assert.Equal(0.175m, price.CachedInputUsdPerMillion);
        Assert.Equal(1.75m, price.CacheWriteUsdPerMillion);
        Assert.Equal(14m, price.OutputUsdPerMillion);
        Assert.False(snapshot.UsedCache);
        Assert.Equal(1, handler.RequestCount);

        string cache = await File.ReadAllTextAsync(cachePath);
        Assert.Contains("gpt-5.3-codex", cache);
        Assert.DoesNotContain("unused-model", cache);
    }

    [Fact]
    public async Task FailedStartupFetch_UsesOnlyMatchingRowsFromDiskCache()
    {
        using var directory = new TestDirectory();
        string cachePath = directory.File("models-dev.json");
        var onlineHandler = new QueueHttpMessageHandler();
        onlineHandler.EnqueueJson(CatalogJson);
        using (var onlineHttpClient = new HttpClient(onlineHandler))
        using (var online = new ModelsDevPricingClient(
                   onlineHttpClient,
                   cachePath,
                   new MutableTimeProvider(Now)))
        {
            await online.GetPricesAsync(["gpt-5.3-codex"]);
        }

        var offlineHandler = new QueueHttpMessageHandler();
        offlineHandler.EnqueueException(new HttpRequestException("offline"));
        using var offlineHttpClient = new HttpClient(offlineHandler);
        using var offline = new ModelsDevPricingClient(
            offlineHttpClient,
            cachePath,
            new MutableTimeProvider(Now.AddDays(1)));

        ModelsDevCatalogSnapshot fallback =
            await offline.GetPricesAsync(["gpt-5.3-codex", "unused-model"]);

        Assert.True(fallback.CatalogAvailable);
        Assert.True(fallback.UsedCache);
        Assert.Single(fallback.Prices);
        Assert.Contains("cached prices", fallback.Warning);
        Assert.Equal(1, offlineHandler.RequestCount);
    }

    private const string CatalogJson =
        """
        {
          "openai": {
            "models": {
              "gpt-5.3-codex": {
                "cost": {
                  "input": 1.75,
                  "cache_read": 0.175,
                  "output": 14
                }
              },
              "unused-model": {
                "cost": {
                  "input": 100,
                  "output": 200
                }
              }
            }
          }
        }
        """;
}
