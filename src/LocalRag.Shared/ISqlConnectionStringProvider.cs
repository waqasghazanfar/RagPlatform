namespace LocalRag.Shared;

/// <summary>
/// Supplies the current read-only SQL Server connection string, or <c>null</c> when none
/// is configured. Backed by the encrypted admin setting (runtime-configurable) with a
/// static-config fallback, so a connection saved on the Admin page applies without a restart.
/// </summary>
public interface ISqlConnectionStringProvider
{
    Task<string?> GetConnectionStringAsync(CancellationToken cancellationToken = default);
}
