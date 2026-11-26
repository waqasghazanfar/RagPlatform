namespace LocalRag.SyncState;

/// <summary>
/// Per-row URL ingestion state, keyed by mapping scope, table and row key. It records which
/// URL a row last indexed so deletes and URL changes can be reconciled, and keeps HTTP
/// validators per row so a URL shared by several rows is indexed for each of them.
/// </summary>
public sealed class UrlRowSyncState
{
    public string MappingScope { get; set; } = "";

    public string TableName { get; set; } = "";

    public string RowKey { get; set; } = "";

    public string Url { get; set; } = "";

    public string? ETag { get; set; }

    public DateTimeOffset? LastModifiedUtc { get; set; }

    public string? ContentHash { get; set; }

    public DateTimeOffset? LastCheckedUtc { get; set; }

    public DateTimeOffset LastSyncedUtc { get; set; }
}
