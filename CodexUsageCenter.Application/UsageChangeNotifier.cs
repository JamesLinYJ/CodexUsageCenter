namespace CodexUsageCenter.Application;

public sealed class UsageDataChangedEventArgs(
    int insertedEvents,
    bool indexRebuilt,
    DateTimeOffset occurredAt) : EventArgs
{
    public int InsertedEvents { get; } = insertedEvents;

    public bool IndexRebuilt { get; } = indexRebuilt;

    public DateTimeOffset OccurredAt { get; } = occurredAt;
}

public interface IUsageChangeNotifier
{
    event EventHandler<UsageDataChangedEventArgs>? UsageDataChanged;

    void Publish(int insertedEvents, bool indexRebuilt = false);
}

public sealed class UsageChangeNotifier : IUsageChangeNotifier
{
    public event EventHandler<UsageDataChangedEventArgs>? UsageDataChanged;

    public void Publish(int insertedEvents, bool indexRebuilt = false)
    {
        if (insertedEvents <= 0 && !indexRebuilt)
        {
            return;
        }

        var eventArgs = new UsageDataChangedEventArgs(
            insertedEvents,
            indexRebuilt,
            DateTimeOffset.UtcNow);
        var handlers = UsageDataChanged?.GetInvocationList() ?? [];
        foreach (var handler in handlers.Cast<EventHandler<UsageDataChangedEventArgs>>())
        {
            try
            {
                handler(this, eventArgs);
            }
            catch
            {
                // A presentation subscriber must never roll back a committed import.
            }
        }
    }
}
