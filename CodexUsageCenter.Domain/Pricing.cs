namespace CodexUsageCenter.Domain;

public sealed record ModelPrice(
    string Model,
    decimal InputUsdPerMillion,
    decimal CachedInputUsdPerMillion,
    decimal CacheWriteUsdPerMillion,
    decimal OutputUsdPerMillion,
    DateTimeOffset UpdatedAt);

public readonly record struct MoneyEstimate(decimal CostUsd, decimal SavingsUsd);

public static class PricingCalculator
{
    private const decimal OneMillion = 1_000_000m;

    public static MoneyEstimate? Calculate(
        string? model,
        TokenUsage usage,
        IEnumerable<ModelPrice> prices)
    {
        ArgumentNullException.ThrowIfNull(usage);
        ArgumentNullException.ThrowIfNull(prices);

        var normalizedModel = ModelNameNormalizer.Normalize(model);
        var price = prices.FirstOrDefault(candidate =>
            string.Equals(
                ModelNameNormalizer.Normalize(candidate.Model),
                normalizedModel,
                StringComparison.Ordinal));

        return Calculate(usage, price);
    }

    public static MoneyEstimate? Calculate(TokenUsage usage, ModelPrice? price)
    {
        ArgumentNullException.ThrowIfNull(usage);
        if (price is null)
        {
            return null;
        }

        Validate(price);

        checked
        {
            var actualInputCost =
                ((decimal)usage.FreshInputTokens * price.InputUsdPerMillion +
                 (decimal)usage.CachedInputTokens * price.CachedInputUsdPerMillion +
                 (decimal)usage.CacheWriteInputTokens * price.CacheWriteUsdPerMillion) /
                OneMillion;
            var outputCost =
                (decimal)usage.OutputTokens * price.OutputUsdPerMillion / OneMillion;
            var baselineInputCost =
                (decimal)usage.InputTokens * price.InputUsdPerMillion / OneMillion;
            var savings = Math.Max(baselineInputCost - actualInputCost, 0m);

            return new MoneyEstimate(actualInputCost + outputCost, savings);
        }
    }

    private static void Validate(ModelPrice price)
    {
        if (string.IsNullOrWhiteSpace(price.Model))
        {
            throw new ArgumentException("A model price must have a model name.", nameof(price));
        }

        if (price.InputUsdPerMillion < 0 ||
            price.CachedInputUsdPerMillion < 0 ||
            price.CacheWriteUsdPerMillion < 0 ||
            price.OutputUsdPerMillion < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(price),
                "Model prices cannot be negative.");
        }
    }
}
