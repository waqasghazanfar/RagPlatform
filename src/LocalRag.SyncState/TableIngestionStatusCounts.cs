namespace LocalRag.SyncState;

public sealed class TableIngestionStatusCounts
{
    public string TableName { get; init; } = "";

    public long IndexedCount { get; init; }

    public long FailedCount { get; init; }

    public long DeadLetteredCount { get; init; }
}
