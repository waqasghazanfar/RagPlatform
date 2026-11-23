namespace LocalRag.SyncState;

public sealed class IngestionQueueMetrics
{
    public int PendingCount { get; init; }

    public int ClaimedCount { get; init; }

    public int DeadLetteredCount { get; init; }

    public TimeSpan? OldestPendingAge { get; init; }
}
