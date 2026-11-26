namespace LocalRag.SyncState;

/// <summary>Generation-scoped state for independent file parts of SQL records.</summary>
public interface ISqlRecordFileStateStore
{
    Task<SqlRecordFileState?> GetAsync(
        string mappingScope, string tableName, string rowKey, string partKey,
        CancellationToken cancellationToken = default);

    Task SaveAsync(SqlRecordFileState state, CancellationToken cancellationToken = default);

    /// <summary>
    /// Examines at most <paramref name="maxCount"/> due parts and returns their distinct
    /// record keys in oldest-check order. Multiple due parts can reduce the result count.
    /// </summary>
    Task<IReadOnlyList<string>> GetDueRecordKeysAsync(
        string mappingScope, string tableName, DateTimeOffset checkedBeforeUtc, int maxCount,
        CancellationToken cancellationToken = default);

    Task DeletePartAsync(
        string mappingScope, string tableName, string rowKey, string partKey,
        CancellationToken cancellationToken = default);

    Task DeleteRecordAsync(
        string mappingScope, string tableName, string rowKey,
        CancellationToken cancellationToken = default);
}
