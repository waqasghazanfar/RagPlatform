namespace LocalRag.SyncState;

public interface ISqlKeylessRecordStore
{
    Task SaveAsync(string table, string key, string payload, Guid scanId, CancellationToken cancellationToken = default);
    Task<string?> GetAsync(string table, string key, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetMissingKeysAsync(
        string table, Guid scanId, string? after, int pageSize, CancellationToken cancellationToken = default);
    Task RemoveMissingAsync(string table, Guid scanId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default);
}
