namespace LocalRag.SyncState;

public interface IIngestionProcessorLock
{
    Task<IAsyncDisposable> AcquireAsync(
        string mappingId,
        string sourceKey,
        CancellationToken cancellationToken = default);
}
