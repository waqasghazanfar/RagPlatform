namespace LocalRag.SyncState;

/// <summary>Persistent download and indexing state for one file column of one SQL record.</summary>
public sealed class SqlRecordFileState
{
    public long IndexGeneration { get; set; }

    public string StateId { get; set; } = "";

    public string RecordId { get; set; } = "";

    public string MappingScope { get; set; } = "";

    public string TableName { get; set; } = "";

    public string RowKey { get; set; } = "";

    public string PartKey { get; set; } = "";

    public string Url { get; set; } = "";

    public string? ETag { get; set; }

    public DateTimeOffset? LastModifiedUtc { get; set; }

    public string? ContentHash { get; set; }

    /// <summary>Hash of the record context used when file chunks were last indexed.</summary>
    public string? ContextHash { get; set; }

    public DateTimeOffset? LastCheckedUtc { get; set; }

    public DateTimeOffset LastSyncedUtc { get; set; }

    public int ConsecutiveMissingCount { get; set; }

    public string? ExtractionError { get; set; }
}
