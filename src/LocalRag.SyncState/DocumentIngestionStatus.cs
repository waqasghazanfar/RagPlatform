namespace LocalRag.SyncState;

public enum DocumentIngestionStatusCode
{
    Indexed,
    Failed,
    DeadLettered,
}

public sealed class DocumentIngestionStatus
{
    public long IndexGeneration { get; set; }

    public string TableName { get; set; } = "";

    public string DocumentKey { get; set; } = "";

    public string SourceVersion { get; set; } = "";

    public DocumentIngestionStatusCode Status { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastAttemptUtc { get; set; }
}
