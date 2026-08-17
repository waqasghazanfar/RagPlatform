namespace LocalRag.SyncState;

/// <summary>A command queued by the admin UI and consumed by the ingestion worker.</summary>
public sealed class PendingCommand
{
    public long Id { get; set; }

    public PendingCommandType Type { get; set; }

    /// <summary>Optional JSON payload (e.g., which mappings to re-ingest).</summary>
    public string? Payload { get; set; }

    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? ProcessedUtc { get; set; }
}
