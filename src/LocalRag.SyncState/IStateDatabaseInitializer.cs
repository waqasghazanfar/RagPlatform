namespace LocalRag.SyncState;

public interface IStateDatabaseInitializer
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
}
