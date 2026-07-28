using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Tests;

public sealed class PricingCalculatorTests
{
    private static readonly DateTimeOffset UpdatedAt =
        new(2026, 7, 28, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Calculate_UsesFreshCacheReadCacheWriteAndOutputPrices()
    {
        var usage = new TokenUsage(1_000, 200, 100, 500, 250);
        var price = new ModelPrice(
            "gpt-5-codex",
            InputUsdPerMillion: 2m,
            CachedInputUsdPerMillion: 0.5m,
            CacheWriteUsdPerMillion: 1m,
            OutputUsdPerMillion: 4m,
            UpdatedAt);

        MoneyEstimate result = PricingCalculator.Calculate(usage, price)!.Value;

        Assert.Equal(0.0036m, result.CostUsd);
        Assert.Equal(0.0004m, result.SavingsUsd);
    }

    [Fact]
    public void Calculate_NormalizesModelAndReturnsNullForUnknownPrice()
    {
        var prices = new[]
        {
            new ModelPrice("gpt-5-codex", 1m, 0.1m, 1m, 5m, UpdatedAt),
        };

        Assert.NotNull(
            PricingCalculator.Calculate(
                " OpenAI/GPT-5-CODEX-2026-07-28 ",
                new TokenUsage(1, 0, 0, 1, 0),
                prices));
        Assert.Null(
            PricingCalculator.Calculate(
                "unpriced-model",
                TokenUsage.Empty,
                prices));
    }

    [Fact]
    public void Calculate_RejectsNegativePrices()
    {
        var price = new ModelPrice("gpt", -1m, 0m, 0m, 0m, UpdatedAt);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => PricingCalculator.Calculate(TokenUsage.Empty, price));
    }
}
