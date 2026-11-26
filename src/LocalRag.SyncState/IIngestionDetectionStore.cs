namespace LocalRag.SyncState;

public interface IIngestionDetectionStore : IAsyncDisposable
{
    /// <summary>The most work items one call may enqueue; larger sets are written in several batches.</summary>
    public const int MaximumBatchSize = 500;

    Task EnqueueBatchAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        CancellationToken cancellationToken = default);

    Task EnqueueBatchAndSetWatermarkAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        string tableName,
        long watermark,
        CancellationToken cancellationToken = default);
}
