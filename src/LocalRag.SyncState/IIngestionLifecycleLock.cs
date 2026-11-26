namespace LocalRag.SyncState;

public interface IIngestionLifecycleLock
{
    Task<IAsyncDisposable?> TryAcquireWorkAsync(CancellationToken cancellationToken = default);
    Task<IAsyncDisposable?> TryAcquireResetAsync(CancellationToken cancellationToken = default);
}
