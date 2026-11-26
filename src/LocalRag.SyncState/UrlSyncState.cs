namespace LocalRag.SyncState;

/// <summary>The last known hash/etag of a downloaded URL, for change detection.</summary>
public sealed class UrlSyncState
{
    public long IndexGeneration { get; set; }

    public string Url { get; set; } = "";

    public string? ETag { get; set; }

    public DateTimeOffset? LastModifiedUtc { get; set; }

    public string? ContentHash { get; set; }

    public DateTimeOffset? LastCheckedUtc { get; set; }

    public DateTimeOffset LastSyncedUtc { get; set; }
}
