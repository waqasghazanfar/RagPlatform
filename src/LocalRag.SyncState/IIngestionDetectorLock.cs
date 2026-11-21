namespace LocalRag.SyncState;

public interface IIngestionDetectorLock
{
    Task<IAsyncDisposable?> TryAcquireAsync(CancellationToken cancellationToken = default);
}
