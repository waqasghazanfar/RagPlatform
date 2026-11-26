namespace LocalRag.SyncState;

public enum IngestionWorkItemStatus
{
    Pending,
    Claimed,
    Completed,
    DeadLettered,
}

public enum IngestionWorkOperation
{
    Upsert,
    Delete,
}

public sealed class IngestionWorkItem
{
    public long Id { get; set; }

    public long IndexGeneration { get; set; }

    public required string MappingId { get; set; }

    public required string SourceKey { get; set; }

    public required string SourceVersion { get; set; }

    public IngestionWorkOperation Operation { get; set; }

    public IngestionWorkItemStatus Status { get; set; }

    public int Attempts { get; set; }

    public DateTimeOffset NotBeforeUtc { get; set; }

    public DateTimeOffset? ClaimedUntilUtc { get; set; }

    public Guid? ClaimToken { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }
}
