using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Tests;

public sealed class TokenUsageTests
{
    [Fact]
    public void DerivedValues_ApplyTokenFormulasWithoutDoubleCountingReasoning()
    {
        var usage = new TokenUsage(
            InputTokens: 1_000,
            CachedInputTokens: 250,
            CacheWriteInputTokens: 100,
            OutputTokens: 400,
            ReasoningOutputTokens: 175);

        Assert.Equal(650UL, usage.FreshInputTokens);
        Assert.Equal(1_400UL, usage.TotalTokens);
        Assert.Equal(0.25d, usage.CacheHitRate);
    }

    [Fact]
    public void FreshInput_ClampsToZeroWhenCachesExceedInput()
    {
        var usage = new TokenUsage(10, 8, 7, 0, 0);

        Assert.Equal(0UL, usage.FreshInputTokens);
    }

    [Fact]
    public void Add_AddsEveryCounter()
    {
        var left = new TokenUsage(10, 2, 3, 4, 1);
        var right = new TokenUsage(20, 4, 5, 6, 2);

        Assert.Equal(new TokenUsage(30, 6, 8, 10, 3), left.Add(right));
        Assert.Equal(left.Add(right), left + right);
    }

    [Fact]
    public void AddAndDerivedValues_ThrowInsteadOfWrapping()
    {
        Assert.Throws<OverflowException>(
            () => new TokenUsage(ulong.MaxValue, 0, 0, 0, 0)
                .Add(new TokenUsage(1, 0, 0, 0, 0)));
        Assert.Throws<OverflowException>(
            () => _ = new TokenUsage(ulong.MaxValue, 0, 0, 1, 0).TotalTokens);
        Assert.Throws<OverflowException>(
            () => _ = new TokenUsage(1, ulong.MaxValue, 1, 0, 0).FreshInputTokens);
    }

    [Fact]
    public void DeltaFrom_ComputesNormalCumulativeDelta()
    {
        var previous = new TokenUsage(100, 25, 10, 50, 15);
        var current = new TokenUsage(160, 40, 12, 80, 20);

        TokenDeltaResult result = current.DeltaFrom(previous);

        Assert.False(result.WasReset);
        Assert.Equal(new TokenUsage(60, 15, 2, 30, 5), result.Delta);
    }

    [Fact]
    public void DeltaFrom_UsesEntireCurrentSnapshotWhenAnyCounterResets()
    {
        var previous = new TokenUsage(100, 25, 10, 50, 15);
        var current = new TokenUsage(160, 20, 12, 80, 20);

        TokenDeltaResult result = current.DeltaFrom(previous);

        Assert.True(result.WasReset);
        Assert.Same(current, result.Delta);
    }
}
