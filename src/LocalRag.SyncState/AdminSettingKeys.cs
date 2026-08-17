namespace LocalRag.SyncState;

/// <summary>Well-known admin-setting keys.</summary>
public static class AdminSettingKeys
{
    /// <summary>The current system instruction text (plain).</summary>
    public const string SystemInstruction = "SystemInstruction";

    /// <summary>The read-only SQL Server connection string (encrypted).</summary>
    public const string SqlConnectionString = "SqlConnectionString";

    /// <summary>The JSON-serialized list of <c>IngestionSourceMapping</c> records (plain).</summary>
    public const string IngestionSources = "IngestionSources";
}
