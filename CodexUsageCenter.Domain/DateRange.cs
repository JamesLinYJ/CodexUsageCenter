namespace CodexUsageCenter.Domain;

public enum DatePreset
{
    Today,
    Yesterday,
    Last7Days,
    Last30Days,
    All,
    Custom
}

public enum TimeResolution
{
    Hour,
    Day,
    Week,
    Month
}

public readonly record struct DateRange
{
    public DateRange(DateTimeOffset start, DateTimeOffset endExclusive)
    {
        if (endExclusive <= start)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endExclusive),
                "The range end must be later than its start.");
        }

        Start = start;
        EndExclusive = endExclusive;
    }

    public DateTimeOffset Start { get; }

    public DateTimeOffset EndExclusive { get; }

    public TimeSpan Duration => EndExclusive - Start;

    public bool Contains(DateTimeOffset value) =>
        value >= Start && value < EndExclusive;

    public static DateRange All { get; } =
        new(DateTimeOffset.MinValue, DateTimeOffset.MaxValue);

    public static DateRange FromPreset(
        DatePreset preset,
        DateTimeOffset now,
        TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);

        if (preset == DatePreset.Custom)
        {
            throw new ArgumentException(
                "A custom preset requires explicit start and end values.",
                nameof(preset));
        }

        if (preset == DatePreset.All)
        {
            return All;
        }

        var localNow = TimeZoneInfo.ConvertTime(now, timeZone);
        var today = localNow.Date;
        var startDate = preset switch
        {
            DatePreset.Today => today,
            DatePreset.Yesterday => today.AddDays(-1),
            DatePreset.Last7Days => today.AddDays(-6),
            DatePreset.Last30Days => today.AddDays(-29),
            _ => throw new ArgumentOutOfRangeException(nameof(preset))
        };
        var endDate = preset == DatePreset.Yesterday
            ? today
            : today.AddDays(1);

        return new DateRange(
            ToUtc(startDate, timeZone),
            ToUtc(endDate, timeZone));
    }

    private static DateTimeOffset ToUtc(DateTime localDate, TimeZoneInfo timeZone)
    {
        var unspecified = DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified);
        return new DateTimeOffset(
            unspecified,
            timeZone.GetUtcOffset(unspecified)).ToUniversalTime();
    }
}
