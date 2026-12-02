namespace LocalRag.SyncState;

/// <summary>Persistence for ingestion worker heartbeats shown in the web UI.</summary>
public interface IIngestionWorkerStatusStore
{
    Task UpsertAsync(IngestionWorkerHeartbeat heartbeat, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IngestionWorkerHeartbeat>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Removes rows of workers that have not reported since <paramref name="olderThanUtc"/>.</summary>
    Task<int> DeleteOlderThanAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default);
}
