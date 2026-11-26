namespace LocalRag.SyncState;

/// <summary>The last processed SQL Server change-tracking version per table.</summary>
public sealed class TableSyncState
{
    public long IndexGeneration { get; set; }

    public string TableName { get; set; } = "";

    public long LastChangeVersion { get; set; }
}
