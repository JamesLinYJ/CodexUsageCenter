using CodexUsageCenter.Application;
using CodexUsageCenter.Domain;
using CodexUsageCenter.Infrastructure.Pricing;

namespace CodexUsageCenter.Tests;

public sealed class PricingServiceTests
{
    private static readonly DateTimeOffset UpdatedAt =
        new(2026, 7, 28, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task FirstLoadCreatesAnEmptyPriceBookForAutomaticDiscovery()
    {
        using var directory = new TestDirectory();
        using var service = new PricingService(directory.File("prices.json"));

        IReadOnlyList<ModelPrice> prices = await service.GetPricesAsync();

        Assert.Empty(prices);
        Assert.Contains("models.dev", PricingService.ExamplePricesNotice);
        Assert.True(File.Exists(service.PriceBookPath));
    }

    [Fact]
    public async Task Upsert_NormalizesProviderAndDateForLookupAndUsesAllFourPrices()
    {
        using var directory = new TestDirectory();
        using var service = new PricingService(directory.File("prices.json"));
        var price = new ModelPrice(
            " OpenAI/GPT-5-Codex-2026-07-28 ",
            2m,
            0.5m,
            1m,
            4m,
            UpdatedAt);
        await service.UpsertPriceAsync(price);

        MoneyEstimate estimate = Assert.IsType<MoneyEstimate>(
            await service.EstimateCostAsync(
                "gpt-5-codex",
                new TokenUsage(1_000, 200, 100, 500, 250)));

        Assert.Equal(0.0036m, estimate.CostUsd);
        Assert.Equal(0.0004m, estimate.SavingsUsd);
        Assert.False(service.IsEditableExample("gpt-5-codex"));
    }

    [Fact]
    public async Task Upsert_RevaluesTheSameHistoricalUsageImmediately()
    {
        using var directory = new TestDirectory();
        using var service = new PricingService(directory.File("prices.json"));
        TokenUsage historical = new(1_000_000, 0, 0, 0, 0);
        var first = new ModelPrice("custom", 1m, 0m, 0m, 0m, UpdatedAt);
        var second = first with
        {
            InputUsdPerMillion = 3m,
            UpdatedAt = UpdatedAt.AddMinutes(1),
        };

        await service.UpsertPriceAsync(first);
        MoneyEstimate before =
            Assert.IsType<MoneyEstimate>(
                await service.EstimateCostAsync("custom", historical));
        await service.UpsertPriceAsync(second);
        MoneyEstimate after =
            Assert.IsType<MoneyEstimate>(
                await service.EstimateCostAsync("custom", historical));

        Assert.Equal(1m, before.CostUsd);
        Assert.Equal(3m, after.CostUsd);
    }

    [Fact]
    public async Task EstimateCost_ReturnsNullForUnknownModel()
    {
        using var directory = new TestDirectory();
        using var service = new PricingService(directory.File("prices.json"));

        Assert.Null(
            await service.EstimateCostAsync("definitely-unknown", TokenUsage.Empty));
    }

    [Fact]
    public async Task ModelsDevSync_OnlyAddsDetectedModelsAndPreservesManualOverride()
    {
        using var directory = new TestDirectory();
        var handler = new QueueHttpMessageHandler();
        handler.EnqueueJson(ModelsDevCatalog());
        using var httpClient = new HttpClient(handler);
        using var service = new PricingService(
            directory.File("prices.json"),
            directory.File("models-dev-cache.json"),
            httpClient,
            new MutableTimeProvider(UpdatedAt));
        await service.UpsertPriceAsync(
            new ModelPrice(
                "gpt-5.6-sol",
                99m,
                9m,
                19m,
                199m,
                UpdatedAt));

        ModelsDevPricingSyncResult result =
            await service.SyncModelsDevPricesAsync(
                ["openai/gpt-5.6-sol", "models/gpt-5.6-luna-20260728"]);
        IReadOnlyList<ModelPrice> prices = await service.GetPricesAsync();

        Assert.Equal(1, handler.RequestCount);
        Assert.Equal(2, result.DetectedModelCount);
        Assert.Equal(2, result.MatchedModelCount);
        Assert.Equal(1, result.UpdatedModelCount);
        Assert.Equal(1, result.ManualOverrideCount);
        Assert.Equal(2, prices.Count);
        ModelPrice manual = Assert.Single(
            prices,
            price => price.Model == "gpt-5.6-sol");
        ModelPrice automatic = Assert.Single(
            prices,
            price => price.Model == "gpt-5.6-luna");
        Assert.Equal(99m, manual.InputUsdPerMillion);
        Assert.Equal(1m, automatic.InputUsdPerMillion);
        Assert.Equal(0.1m, automatic.CachedInputUsdPerMillion);
        Assert.Equal(1.25m, automatic.CacheWriteUsdPerMillion);
        Assert.Equal(6m, automatic.OutputUsdPerMillion);
        Assert.DoesNotContain(
            prices,
            price => price.Model == "unused-model");
    }

    private static string ModelsDevCatalog() =>
        """
        {
          "openai": {
            "models": {
              "gpt-5.6-sol": {
                "cost": {
                  "input": 5,
                  "cache_read": 0.5,
                  "cache_write": 6.25,
                  "output": 30
                }
              },
              "gpt-5.6-luna": {
                "cost": {
                  "input": 1,
                  "cache_read": 0.1,
                  "cache_write": 1.25,
                  "output": 6
                }
              },
              "unused-model": {
                "cost": {
                  "input": 123,
                  "output": 456
                }
              }
            }
          }
        }
        """;
}
