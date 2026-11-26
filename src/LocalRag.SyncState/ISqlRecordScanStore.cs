namespace LocalRag.SyncState;

public interface ISqlRecordScanStore
{
    Task<string?> GetIndexedVersionAsync(string table, string key, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> GetKnownKeysAsync(
        string table, string? afterKey, int pageSize, CancellationToken cancellationToken = default);
}
