using CodexUsageCenter.Infrastructure.ExchangeRates;

namespace CodexUsageCenter.Tests;

public sealed class EcbExchangeRateServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 7, 28, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task XmlParsing_AddsEurAndConvertsThroughEurBridge()
    {
        using var directory = new TestDirectory();
        var handler = new QueueHttpMessageHandler();
        handler.EnqueueXml(Xml(usd: "1.20", cny: "8.40"));
        using var httpClient = new HttpClient(handler);
        using var service = new EcbExchangeRateService(
            httpClient,
            directory.File("rates.json"),
            new MutableTimeProvider(Now));

        var snapshot = await service.GetSnapshotAsync();
        decimal cny = await service.ConvertFromUsdAsync(10m, "cny");

        Assert.Equal(1m, snapshot.RatesFromEur["EUR"]);
        Assert.Equal(1.20m, snapshot.RatesFromEur["USD"]);
        Assert.Equal(8.40m, snapshot.RatesFromEur["CNY"]);
        Assert.Equal(
            new DateTimeOffset(2026, 7, 28, 0, 0, 0, TimeSpan.Zero),
            snapshot.PublishedAt);
        Assert.Equal(70m, cny);
        Assert.False(snapshot.IsStale);
        Assert.Null(snapshot.Warning);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task Cache_IsFreshThrough24HoursAndRefreshesAfterwards()
    {
        using var directory = new TestDirectory();
        var handler = new QueueHttpMessageHandler();
        handler.EnqueueXml(Xml(usd: "1.20", cny: "8.40"));
        handler.EnqueueXml(Xml(usd: "1.25", cny: "8.75"));
        var clock = new MutableTimeProvider(Now);
        using var httpClient = new HttpClient(handler);
        using var service = new EcbExchangeRateService(
            httpClient,
            directory.File("rates.json"),
            clock);

        Assert.Equal(1.20m, (await service.GetSnapshotAsync()).RatesFromEur["USD"]);
        clock.Advance(TimeSpan.FromHours(24));
        Assert.Equal(1.20m, (await service.GetSnapshotAsync()).RatesFromEur["USD"]);
        Assert.Equal(1, handler.RequestCount);

        clock.Advance(TimeSpan.FromTicks(1));
        Assert.Equal(1.25m, (await service.GetSnapshotAsync()).RatesFromEur["USD"]);
        Assert.Equal(2, handler.RequestCount);
    }

    [Fact]
    public async Task FailedRefresh_UsesStaleDiskCacheAfterRestart()
    {
        using var directory = new TestDirectory();
        string cachePath = directory.File("rates.json");
        var clock = new MutableTimeProvider(Now);

        var onlineHandler = new QueueHttpMessageHandler();
        onlineHandler.EnqueueXml(Xml(usd: "1.20", cny: "8.40"));
        using (var onlineClient = new HttpClient(onlineHandler))
        using (var online = new EcbExchangeRateService(onlineClient, cachePath, clock))
        {
            await online.GetSnapshotAsync();
        }

        clock.Advance(TimeSpan.FromHours(25));
        var offlineHandler = new QueueHttpMessageHandler();
        offlineHandler.EnqueueException(new HttpRequestException("offline"));
        using var offlineClient = new HttpClient(offlineHandler);
        using var offline = new EcbExchangeRateService(
            offlineClient,
            cachePath,
            clock);

        var fallback = await offline.GetSnapshotAsync();

        Assert.True(fallback.IsStale);
        Assert.Equal(1.20m, fallback.RatesFromEur["USD"]);
        Assert.Contains("cached rates", fallback.Warning, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, offlineHandler.RequestCount);
    }

    [Fact]
    public async Task FailedRefreshWithoutCache_ThrowsUnavailable()
    {
        using var directory = new TestDirectory();
        var handler = new QueueHttpMessageHandler();
        handler.EnqueueException(new HttpRequestException("offline"));
        using var httpClient = new HttpClient(handler);
        using var service = new EcbExchangeRateService(
            httpClient,
            directory.File("missing-cache.json"),
            new MutableTimeProvider(Now));

        await Assert.ThrowsAsync<ExchangeRateUnavailableException>(
            () => service.GetSnapshotAsync());
    }

    [Fact]
    public async Task UsdConversion_DoesNotRequireNetwork()
    {
        using var directory = new TestDirectory();
        var handler = new QueueHttpMessageHandler();
        using var httpClient = new HttpClient(handler);
        using var service = new EcbExchangeRateService(
            httpClient,
            directory.File("rates.json"),
            new MutableTimeProvider(Now));

        Assert.Equal(12.34m, await service.ConvertFromUsdAsync(12.34m, "usd"));
        Assert.Equal(0, handler.RequestCount);
    }

    private static string Xml(string usd, string cny) =>
        $$"""
          <?xml version="1.0" encoding="UTF-8"?>
          <gesmes:Envelope
              xmlns:gesmes="http://www.gesmes.org/xml/2002-08-01"
              xmlns="http://www.ecb.int/vocabulary/2002-08-01/eurofxref">
            <Cube>
              <Cube time="2026-07-28">
                <Cube currency="USD" rate="{{usd}}"/>
                <Cube currency="CNY" rate="{{cny}}"/>
                <Cube currency="JPY" rate="180.00"/>
              </Cube>
            </Cube>
          </gesmes:Envelope>
          """;
}
