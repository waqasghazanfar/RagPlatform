namespace LocalRag.SyncState;

public sealed class MappingIngestionQueueMetrics
{
    public string MappingId { get; init; } = "";

    public int PendingCount { get; init; }

    public int ClaimedCount { get; init; }

    public int DeadLetteredCount { get; init; }
}
