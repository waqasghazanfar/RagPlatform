namespace LocalRag.SyncState;

public interface ISqliteStateImporter
{
    Task<SqliteStateImportResult> ImportAsync(
        string sqliteDatabasePath,
        CancellationToken cancellationToken = default);
}

public sealed record SqliteStateImportResult(
    int AdminSettings,
    int TableSyncStates,
    int UrlSyncStates,
    int PendingCommands,
    int DataProtectionKeys);
