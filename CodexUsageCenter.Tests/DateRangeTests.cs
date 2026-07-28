using CodexUsageCenter.Domain;

namespace CodexUsageCenter.Tests;

public sealed class DateRangeTests
{
    private static readonly TimeZoneInfo ChinaTime =
        TimeZoneInfo.CreateCustomTimeZone(
            "Test UTC+08",
            TimeSpan.FromHours(8),
            "Test UTC+08",
            "Test UTC+08");

    [Fact]
    public void Constructor_UsesExclusiveEnd()
    {
        DateTimeOffset start = new(2026, 7, 1, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset end = start.AddHours(1);
        var range = new DateRange(start, end);

        Assert.True(range.Contains(start));
        Assert.True(range.Contains(end.AddTicks(-1)));
        Assert.False(range.Contains(end));
        Assert.Equal(TimeSpan.FromHours(1), range.Duration);
    }

    [Fact]
    public void Constructor_RejectsEmptyOrBackwardsRange()
    {
        DateTimeOffset value = DateTimeOffset.UtcNow;

        Assert.Throws<ArgumentOutOfRangeException>(() => new DateRange(value, value));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DateRange(value, value.AddTicks(-1)));
    }

    [Theory]
    [InlineData(DatePreset.Today, "2026-07-27T16:00:00+00:00", "2026-07-28T16:00:00+00:00")]
    [InlineData(DatePreset.Yesterday, "2026-07-26T16:00:00+00:00", "2026-07-27T16:00:00+00:00")]
    [InlineData(DatePreset.Last7Days, "2026-07-21T16:00:00+00:00", "2026-07-28T16:00:00+00:00")]
    [InlineData(DatePreset.Last30Days, "2026-06-28T16:00:00+00:00", "2026-07-28T16:00:00+00:00")]
    public void FromPreset_UsesLocalCalendarBoundaries(
        DatePreset preset,
        string expectedStart,
        string expectedEnd)
    {
        DateTimeOffset now = DateTimeOffset.Parse("2026-07-28T09:30:00+00:00");

        DateRange range = DateRange.FromPreset(preset, now, ChinaTime);

        Assert.Equal(DateTimeOffset.Parse(expectedStart), range.Start);
        Assert.Equal(DateTimeOffset.Parse(expectedEnd), range.EndExclusive);
    }

    [Fact]
    public void FromPreset_AllReturnsCompleteRangeAndCustomRequiresExplicitDates()
    {
        Assert.Equal(
            DateRange.All,
            DateRange.FromPreset(DatePreset.All, DateTimeOffset.UtcNow, ChinaTime));
        Assert.Throws<ArgumentException>(
            () => DateRange.FromPreset(
                DatePreset.Custom,
                DateTimeOffset.UtcNow,
                ChinaTime));
    }
}
