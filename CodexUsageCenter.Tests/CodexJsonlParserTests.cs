using System.Text.Json;
using CodexUsageCenter.Infrastructure.Importing;

namespace CodexUsageCenter.Tests;

public sealed class CodexJsonlParserTests
{
    private static readonly DateTimeOffset Fallback =
        new(2026, 7, 28, 1, 2, 3, TimeSpan.Zero);

    [Fact]
    public async Task ParseIncremental_TotalCountersProduceCheckedDeltasAndTrackModel()
    {
        using var directory = new TestDirectory();
        string path = directory.File("rollout-test.jsonl");
        await File.WriteAllTextAsync(
            path,
            SessionMeta("11111111-1111-4111-8111-111111111111") +
            TurnContext("OpenAI/GPT-5.3-Codex-2026-07-28") +
            TotalAndLastTokenEvent(
                input: 100,
                cached: 30,
                cacheWrite: 10,
                output: 20,
                reasoning: 5,
                lastInput: 999) +
            TotalAndLastTokenEvent(
                input: 150,
                cached: 45,
                cacheWrite: 12,
                output: 35,
                reasoning: 9,
                lastInput: 999));

        ParsedCodexChunk result = await new CodexJsonlParser().ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        Assert.False(result.HasPartialTail);
        Assert.Equal(new FileInfo(path).Length, result.State.ByteOffset);
        Assert.Equal("11111111-1111-4111-8111-111111111111", result.State.SessionId);
        Assert.Equal("gpt-5.3-codex", result.State.CurrentModel);
        Assert.Equal(2, result.TokenEvents.Count);
        Assert.Equal(
            new ParsedTokenUsage(100, 30, 10, 20, 5),
            result.TokenEvents[0].Tokens);
        Assert.Equal(
            new ParsedTokenUsage(50, 15, 2, 15, 4),
            result.TokenEvents[1].Tokens);
        Assert.All(result.TokenEvents, item => Assert.True(item.ReasoningAvailable));
        Assert.Equal([1L, 2L], result.TokenEvents.Select(item => item.EventIndex));
    }

    [Fact]
    public async Task ParseIncremental_LastUsageAndCacheAliasesAreSupported()
    {
        using var directory = new TestDirectory();
        string path = directory.File("last.jsonl");
        await File.WriteAllTextAsync(
            path,
            TokenEventWithLastAliases(
                model: "models/gpt-5.2-codex-20260728",
                input: 55,
                cacheRead: 22,
                cacheCreation: 7,
                output: 11,
                reasoning: 3));

        ParsedCodexChunk result = await new CodexJsonlParser().ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        ParsedUsageEvent parsed = Assert.Single(result.TokenEvents);
        Assert.Equal(new ParsedTokenUsage(55, 22, 7, 11, 3), parsed.Tokens);
        Assert.Equal("gpt-5.2-codex", parsed.Model);
        Assert.Equal("models/gpt-5.2-codex-20260728", parsed.RawModel);
        Assert.Null(result.State.CumulativeTokens);
    }

    [Fact]
    public async Task ParseIncremental_CounterRegressionUsesCurrentSnapshotAndReportsReset()
    {
        using var directory = new TestDirectory();
        string path = directory.File("reset.jsonl");
        await File.WriteAllTextAsync(
            path,
            TotalTokenEvent(100, 40, 10, 50, 20) +
            TotalTokenEvent(10, 4, 1, 5, 2));

        ParsedCodexChunk result = await new CodexJsonlParser().ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        Assert.Equal(2, result.TokenEvents.Count);
        ParsedUsageEvent reset = result.TokenEvents[1];
        Assert.True(reset.CounterReset);
        Assert.Equal(new ParsedTokenUsage(10, 4, 1, 5, 2), reset.Tokens);
        Assert.Contains(
            result.Diagnostics,
            message => message.Contains("reset", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ParseIncremental_OnlyFirstSessionMetaDefinesRootLineage()
    {
        using var directory = new TestDirectory();
        string path = directory.File("root-meta.jsonl");
        await File.WriteAllTextAsync(
            path,
            SessionMetaWithParent(
                "11111111-1111-4111-8111-111111111111",
                "22222222-2222-4222-8222-222222222222") +
            SessionMetaWithParent(
                "33333333-3333-4333-8333-333333333333",
                "44444444-4444-4444-8444-444444444444") +
            TotalTokenEvent(10, 2, 1, 3, 1));

        ParsedCodexChunk result = await new CodexJsonlParser().ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        Assert.Equal(
            "11111111-1111-4111-8111-111111111111",
            result.State.SessionId);
        Assert.Equal(
            "22222222-2222-4222-8222-222222222222",
            result.State.ParentSessionId);
        Assert.DoesNotContain(
            result.Diagnostics,
            message => message.Contains(
                "metadata changed",
                StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ParseIncremental_DoesNotAdvancePastPartialTailAndRetriesItLater()
    {
        using var directory = new TestDirectory();
        string path = directory.File("active.jsonl");
        string complete = SessionMeta("22222222-2222-4222-8222-222222222222");
        string pendingLine = TotalTokenEvent(12, 3, 1, 4, 2).TrimEnd('\n');
        int split = pendingLine.Length - 3;
        await File.WriteAllTextAsync(path, complete + pendingLine[..split]);
        var parser = new CodexJsonlParser();

        ParsedCodexChunk first = await parser.ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        Assert.True(first.HasPartialTail);
        Assert.Empty(first.TokenEvents);
        Assert.Equal(
            System.Text.Encoding.UTF8.GetByteCount(complete),
            first.State.ByteOffset);

        await File.AppendAllTextAsync(path, pendingLine[split..]);
        ParsedCodexChunk second = await parser.ParseIncrementalAsync(
            path,
            first.State,
            Fallback,
            CancellationToken.None);

        Assert.False(second.HasPartialTail);
        Assert.Equal(new ParsedTokenUsage(12, 3, 1, 4, 2), Assert.Single(second.TokenEvents).Tokens);
        Assert.Equal(new FileInfo(path).Length, second.State.ByteOffset);
    }

    [Fact]
    public async Task ParseIncremental_CompleteJsonWithoutTrailingNewlineIsCommitted()
    {
        using var directory = new TestDirectory();
        string path = directory.File("complete-tail.jsonl");
        string content =
            SessionMeta("66666666-6666-4666-8666-666666666666") +
            TotalTokenEvent(21, 4, 2, 7, 1).TrimEnd('\n');
        await File.WriteAllTextAsync(path, content);

        ParsedCodexChunk result = await new CodexJsonlParser().ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        Assert.False(result.HasPartialTail);
        Assert.Equal(new FileInfo(path).Length, result.State.ByteOffset);
        Assert.Equal(
            new ParsedTokenUsage(21, 4, 2, 7, 1),
            Assert.Single(result.TokenEvents).Tokens);
    }

    [Theory]
    [InlineData("null", "unsigned integer")]
    [InlineData("true", "unsigned integer")]
    [InlineData("-1", "cannot be negative")]
    [InlineData("1.5", "without a fraction")]
    [InlineData("1e3", "without a fraction")]
    [InlineData("\"12\"", "unsigned integer")]
    public async Task ParseIncremental_InvalidTokenValueThrowsWithPropertyDiagnostic(
        string rawValue,
        string expectedDiagnostic)
    {
        using var directory = new TestDirectory();
        string path = directory.File("invalid-token.jsonl");
        await File.WriteAllTextAsync(path, RawInputTokenEvent(rawValue));

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => new CodexJsonlParser().ParseIncrementalAsync(
                path,
                ParserState.Empty,
                Fallback,
                CancellationToken.None));

        Assert.Contains("input_tokens", error.Message, StringComparison.Ordinal);
        Assert.Contains(expectedDiagnostic, error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("byte", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ParseIncremental_UInt64OverflowThrowsWithTokenDiagnostic()
    {
        using var directory = new TestDirectory();
        string path = directory.File("overflow-token.jsonl");
        await File.WriteAllTextAsync(
            path,
            RawInputTokenEvent("18446744073709551616"));

        OverflowException error = await Assert.ThrowsAsync<OverflowException>(
            () => new CodexJsonlParser().ParseIncrementalAsync(
                path,
                ParserState.Empty,
                Fallback,
                CancellationToken.None));

        Assert.Contains("input_tokens", error.Message, StringComparison.Ordinal);
        Assert.Contains("UInt64", error.Message, StringComparison.Ordinal);
        Assert.Contains("byte", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SignatureScan_StopsAtCutoffBeforeValidatingLaterTokenPayload()
    {
        using var directory = new TestDirectory();
        string path = directory.File("signature-cutoff.jsonl");
        await File.WriteAllTextAsync(
            path,
            SessionMeta("77777777-7777-4777-8777-777777777777") +
            TotalTokenEventAt(10, 2, 1, 3, 1, "2026-07-28T01:00:00Z") +
            RawInputTokenEvent(
                "18446744073709551616",
                "2026-07-28T02:00:00Z"));

        IReadOnlyList<TokenUsageSignature> signatures =
            await new CodexJsonlParser().ReadSignaturesBeforeAsync(
                path,
                DateTimeOffset.Parse("2026-07-28T02:00:00Z"),
                CancellationToken.None);

        Assert.Single(signatures);
    }

    [Fact]
    public async Task ParseIncremental_SkipsMalformedRelevantJsonAndContinues()
    {
        using var directory = new TestDirectory();
        string path = directory.File("malformed.jsonl");
        await File.WriteAllTextAsync(
            path,
            "{\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\"\n" +
            TotalTokenEvent(12, 3, 1, 4, 2));

        ParsedCodexChunk result = await new CodexJsonlParser().ParseIncrementalAsync(
            path,
            ParserState.Empty,
            Fallback,
            CancellationToken.None);

        Assert.Equal(1, result.MalformedRelevantLines);
        Assert.Single(result.TokenEvents);
    }

    [Fact]
    public void NormalizeModelAndRolloutId_HandleCodexFileConventions()
    {
        Assert.Equal(
            "gpt-5.3-codex",
            CodexJsonlParser.NormalizeModel("openai/GPT-5.3-Codex-2026-07-28"));
        Assert.Equal(
            "33333333-3333-4333-8333-333333333333",
            CodexJsonlParser.GetRolloutId(
                @"C:\.codex\sessions\rollout-2026-07-28-33333333-3333-4333-8333-333333333333.jsonl"));
        Assert.Null(CodexJsonlParser.GetRolloutId("not-a-rollout.jsonl"));
    }

    private static string SessionMeta(string id) =>
        Line(new
        {
            type = "session_meta",
            timestamp = "2026-07-28T01:00:00Z",
            payload = new { id },
        });

    private static string SessionMetaWithParent(string id, string parentId) =>
        Line(new
        {
            type = "session_meta",
            timestamp = "2026-07-28T01:00:00Z",
            payload = new
            {
                id,
                forked_from_id = parentId,
            },
        });

    private static string TurnContext(string model) =>
        Line(new
        {
            type = "turn_context",
            timestamp = "2026-07-28T01:01:00Z",
            payload = new { model },
        });

    private static string TotalTokenEvent(
        ulong input,
        ulong cached,
        ulong cacheWrite,
        ulong output,
        ulong reasoning) =>
        TotalTokenEventAt(
            input,
            cached,
            cacheWrite,
            output,
            reasoning,
            "2026-07-28T01:02:00Z");

    private static string TotalTokenEventAt(
        ulong input,
        ulong cached,
        ulong cacheWrite,
        ulong output,
        ulong reasoning,
        string timestamp) =>
        Line(new
        {
            type = "event_msg",
            timestamp,
            payload = new
            {
                type = "token_count",
                info = new
                {
                    total_token_usage = new
                    {
                        input_tokens = input,
                        cached_input_tokens = cached,
                        cache_write_input_tokens = cacheWrite,
                        output_tokens = output,
                        reasoning_output_tokens = reasoning,
                    },
                },
            },
        });

    private static string RawInputTokenEvent(
        string rawInputValue,
        string timestamp = "2026-07-28T01:02:00Z") =>
        "{\"type\":\"event_msg\",\"timestamp\":\"" + timestamp +
        "\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":" +
        "{\"input_tokens\":" + rawInputValue +
        ",\"cached_input_tokens\":0,\"cache_write_input_tokens\":0," +
        "\"output_tokens\":0,\"reasoning_output_tokens\":0}}}}";

    private static string TotalAndLastTokenEvent(
        ulong input,
        ulong cached,
        ulong cacheWrite,
        ulong output,
        ulong reasoning,
        ulong lastInput) =>
        Line(new
        {
            type = "event_msg",
            timestamp = "2026-07-28T01:02:00Z",
            payload = new
            {
                type = "token_count",
                info = new
                {
                    total_token_usage = new
                    {
                        input_tokens = input,
                        cached_input_tokens = cached,
                        cache_write_input_tokens = cacheWrite,
                        output_tokens = output,
                        reasoning_output_tokens = reasoning,
                    },
                    last_token_usage = new
                    {
                        input_tokens = lastInput,
                        cached_input_tokens = 999UL,
                        cache_write_input_tokens = 999UL,
                        output_tokens = 999UL,
                    },
                },
            },
        });

    private static string TokenEventWithLastAliases(
        string model,
        ulong input,
        ulong cacheRead,
        ulong cacheCreation,
        ulong output,
        ulong reasoning) =>
        Line(new
        {
            type = "event_msg",
            timestamp = "2026-07-28T01:02:00Z",
            payload = new
            {
                type = "token_count",
                info = new
                {
                    model,
                    last_token_usage = new
                    {
                        input_tokens = input,
                        cache_read_input_tokens = cacheRead,
                        cache_creation_tokens = cacheCreation,
                        output_tokens = output,
                        reasoning_output_tokens = reasoning,
                    },
                },
            },
        });

    private static string Line<T>(T value) => JsonSerializer.Serialize(value) + "\n";
}
