using System.Text.Json;
using CodexUsageCenter.Infrastructure.Importing;
using CodexUsageCenter.Infrastructure.Persistence;

namespace CodexUsageCenter.Tests;

public sealed class ReplayResolutionContextTests
{
    [Fact]
    public async Task SignatureScan_HandlesNonMonotonicParentTimestamps()
    {
        using var directory = new TestDirectory();
        string databasePath = directory.File("usage.db");
        string parentPath = directory.File(
            "rollout-2026-07-28-11111111-1111-4111-8111-111111111111.jsonl");
        var cutoff = DateTimeOffset.Parse("2026-07-28T03:00:05Z");

        await File.WriteAllTextAsync(
            parentPath,
            TokenEvent(100, "2026-07-28T03:00:01Z") +
            TokenEvent(200, "2026-07-28T03:00:06Z") +
            TokenEvent(300, "2026-07-28T03:00:02Z"));

        var repository = new SQLiteUsageRepository(databasePath);
        var context = new ReplayResolutionContext(
            repository,
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["11111111-1111-4111-8111-111111111111"] = [parentPath],
            },
            new Dictionary<string, DateTimeOffset>
            {
                ["11111111-1111-4111-8111-111111111111"] = cutoff,
            });

        IReadOnlyList<TokenUsageSignature> signatures =
            await context.GetSignaturesBeforeAsync(
                "11111111-1111-4111-8111-111111111111",
                parentPath,
                cutoff,
                CancellationToken.None);

        Assert.Equal(2, signatures.Count);
        Assert.Equal(100UL, signatures[0].Total!.InputTokens.GetValueOrDefault());
        Assert.Equal(300UL, signatures[1].Total!.InputTokens.GetValueOrDefault());
    }

    [Fact]
    public async Task SignatureScan_DefersWhenParentHasNotReachedForkTimestamp()
    {
        using var directory = new TestDirectory();
        string parentPath = directory.File(
            "rollout-2026-07-28-22222222-2222-4222-8222-222222222222.jsonl");
        var cutoff = DateTimeOffset.Parse("2026-07-28T03:00:05Z");
        await File.WriteAllTextAsync(
            parentPath,
            TokenEvent(100, "2026-07-28T03:00:01Z"));

        var context = new ReplayResolutionContext(
            new SQLiteUsageRepository(directory.File("usage.db")),
            new Dictionary<string, IReadOnlyList<string>>
            {
                ["22222222-2222-4222-8222-222222222222"] = [parentPath],
            },
            new Dictionary<string, DateTimeOffset>
            {
                ["22222222-2222-4222-8222-222222222222"] = cutoff,
            });

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => context.GetSignaturesBeforeAsync(
                "22222222-2222-4222-8222-222222222222",
                parentPath,
                cutoff,
                CancellationToken.None));

        Assert.Contains("fork timestamp", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    private static string TokenEvent(ulong input, string timestamp) =>
        JsonSerializer.Serialize(new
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
                        cached_input_tokens = input / 2,
                        output_tokens = input / 10,
                    },
                },
            },
        }) + "\n";
}
