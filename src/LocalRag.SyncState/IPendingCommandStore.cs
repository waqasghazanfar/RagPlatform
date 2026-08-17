namespace LocalRag.SyncState;

/// <summary>Persistence for admin-triggered pending commands (reset / re-ingest).</summary>
public interface IPendingCommandStore
{
    Task<long> AddAsync(PendingCommandType type, string? payload, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PendingCommand>> GetPendingAsync(CancellationToken cancellationToken = default);

    Task MarkProcessedAsync(long id, CancellationToken cancellationToken = default);
}
