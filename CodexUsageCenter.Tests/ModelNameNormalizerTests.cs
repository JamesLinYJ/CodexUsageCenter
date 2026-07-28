using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Tests;

public sealed class ModelNameNormalizerTests
{
    [Theory]
    [InlineData(null, "unknown")]
    [InlineData("", "unknown")]
    [InlineData("   ", "unknown")]
    [InlineData(" GPT-5-Codex ", "gpt-5-codex")]
    [InlineData("openai/GPT-5 Codex-2026-07-28", "gpt-5-codex")]
    [InlineData("OPENAI:GPT-5-CODEX-20260728@deployment-a", "gpt-5-codex")]
    [InlineData("models/gpt-5-codex", "gpt-5-codex")]
    public void Normalize_ProducesStablePricingKey(string? raw, string expected)
    {
        Assert.Equal(expected, ModelNameNormalizer.Normalize(raw));
    }
}
