namespace LocalRag.SyncState;

public interface IIngestionDetectorLock
{
    Task<IIngestionDetectionStore?> TryAcquireAsync(CancellationToken cancellationToken = default);
}
