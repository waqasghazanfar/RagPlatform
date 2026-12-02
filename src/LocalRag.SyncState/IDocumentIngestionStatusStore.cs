namespace LocalRag.SyncState;

public interface IDocumentIngestionStatusStore
{
    Task<DocumentIngestionStatusCounts> GetCountsAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TableIngestionStatusCounts>> GetCountsByTableAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentIngestionStatus>> GetFailuresAsync(
        int maxCount = 100,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<DocumentIngestionStatus>> GetRetryableFailuresAsync(
        string tableName,
        int maximumAttempts,
        int maxCount,
        CancellationToken cancellationToken = default);

    Task<DocumentIngestionStatus> RecordFailureAsync(
        string tableName,
        string documentKey,
        string sourceVersion,
        string error,
        int maximumAttempts,
        CancellationToken cancellationToken = default);

    Task MarkIndexedAsync(
        string tableName,
        string documentKey,
        string sourceVersion,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(string tableName, string documentKey, CancellationToken cancellationToken = default);

    Task<bool> RetryAsync(string tableName, string documentKey, CancellationToken cancellationToken = default);
}
