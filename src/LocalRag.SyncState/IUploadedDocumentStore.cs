namespace LocalRag.SyncState;

public interface IUploadedDocumentStore
{
    const string SourceScope = "localrag:uploaded-documents";
    const int MaxFileBytes = 20 * 1024 * 1024;
    const int PageSize = 50;

    Task<Guid> AddAsync(string fileName, byte[] content, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<UploadedDocumentSummary>> ListAsync(int offset, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Guid>> GetWorkIdsAsync(long generation, CancellationToken cancellationToken = default);
    Task<UploadedDocument?> GetAsync(Guid id, CancellationToken cancellationToken = default);
    Task MarkIndexedAsync(Guid id, long generation, CancellationToken cancellationToken = default);
    Task MarkFailedAsync(Guid id, string error, CancellationToken cancellationToken = default);
    Task QueueReindexAsync(CancellationToken cancellationToken = default);
    Task RetryAsync(Guid id, CancellationToken cancellationToken = default);
    Task RequestDeletionAsync(Guid id, CancellationToken cancellationToken = default);
    Task CompleteDeletionAsync(Guid id, CancellationToken cancellationToken = default);
}
