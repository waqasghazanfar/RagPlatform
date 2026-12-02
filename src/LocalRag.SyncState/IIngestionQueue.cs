namespace LocalRag.SyncState;

public interface IIngestionQueue
{
    Task EnqueueAsync(
        string mappingId,
        string sourceKey,
        string sourceVersion,
        IngestionWorkOperation operation,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IngestionWorkItem>> ClaimAsync(
        int maxCount,
        TimeSpan claimDuration,
        CancellationToken cancellationToken = default);

    Task<bool> IsClaimCurrentAsync(long id, Guid claimToken, CancellationToken cancellationToken = default);

    Task<bool> CompleteAsync(long id, Guid claimToken, CancellationToken cancellationToken = default);

    Task<bool> RetryAsync(
        long id,
        Guid claimToken,
        string error,
        DateTimeOffset notBeforeUtc,
        int maxAttempts,
        CancellationToken cancellationToken = default);

    Task<IngestionQueueMetrics> GetMetricsAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MappingIngestionQueueMetrics>> GetMetricsByMappingAsync(
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IngestionWorkItem>> GetDeadLettersAsync(
        int maxCount = 100,
        CancellationToken cancellationToken = default);

    Task<bool> DeadLetterAsync(
        long id,
        Guid claimToken,
        string error,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a dead-lettered item back to Pending with a fresh attempt budget, unless newer
    /// work for the same mapping/source already exists, in which case the stale dead letter
    /// is closed as superseded.
    /// </summary>
    Task<DeadLetterRequeueResult> RequeueDeadLetterAsync(long id, CancellationToken cancellationToken = default);

    /// <summary>Closes a dead-lettered item without reprocessing it; its last error is retained.</summary>
    Task<bool> DiscardDeadLetterAsync(long id, CancellationToken cancellationToken = default);
}

public enum DeadLetterRequeueResult
{
    Requeued,
    Superseded,
    NotFound,
}
