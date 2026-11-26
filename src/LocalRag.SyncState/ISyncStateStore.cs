namespace LocalRag.SyncState;

/// <summary>
/// Persistence for ingestion sync state: last processed change version per table,
/// and each URL's content hash, HTTP validators and last check time.
/// </summary>
public interface ISyncStateStore
{
    Task<long?> GetLastChangeVersionAsync(string tableName, CancellationToken cancellationToken = default);

    Task SetLastChangeVersionAsync(string tableName, long version, CancellationToken cancellationToken = default);

    Task<UrlSyncState?> GetUrlStateAsync(string url, CancellationToken cancellationToken = default);

    Task SetUrlStateAsync(UrlSyncState state, CancellationToken cancellationToken = default);

    Task<UrlRowSyncState?> GetUrlRowStateAsync(
        string mappingScope,
        string tableName,
        string rowKey,
        CancellationToken cancellationToken = default);

    Task SetUrlRowStateAsync(UrlRowSyncState state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Row keys of a mapping whose last check is older than <paramref name="checkedBeforeUtc"/>, oldest first,
    /// so linked files are rechecked even when their records do not change.
    /// </summary>
    Task<IReadOnlyList<string>> GetUrlRowKeysCheckedBeforeAsync(
        string mappingScope,
        string tableName,
        DateTimeOffset checkedBeforeUtc,
        int maxCount,
        CancellationToken cancellationToken = default);

    Task DeleteUrlRowStateAsync(
        string mappingScope,
        string tableName,
        string rowKey,
        CancellationToken cancellationToken = default);

    /// <summary>True when another row in the same mapping scope still points at <paramref name="url"/>.</summary>
    Task<bool> IsUrlUsedByOtherRowAsync(
        string mappingScope,
        string url,
        string excludingTableName,
        string excludingRowKey,
        CancellationToken cancellationToken = default);

    /// <summary>Clears all ingestion sync state (table versions and URL hashes).</summary>
    Task ClearAllAsync(CancellationToken cancellationToken = default);
}
