namespace LocalRag.SyncState;

public interface IIngestionDetectionStore
{
    Task EnqueueBatchAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        CancellationToken cancellationToken = default);

    Task EnqueueBatchAndSetWatermarkAsync(
        IReadOnlyList<DetectedIngestionWorkItem> items,
        string tableName,
        long watermark,
        CancellationToken cancellationToken = default);
}
