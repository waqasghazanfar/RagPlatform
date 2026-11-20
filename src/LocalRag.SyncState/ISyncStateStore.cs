namespace LocalRag.SyncState;

/// <summary>
/// Persistence for ingestion sync state: last processed change version per table,
/// and last known hash/etag per URL.
/// </summary>
public interface ISyncStateStore
{
    Task EnsureCreatedAsync(CancellationToken cancellationToken = default);

    Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default);

    Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default);

    Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default);

    Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default);

    /// <summary>Clears all ingestion sync state (table versions and URL hashes).</summary>
    Task ClearAllAsync(CancellationToken cancellationToken = default);
}
