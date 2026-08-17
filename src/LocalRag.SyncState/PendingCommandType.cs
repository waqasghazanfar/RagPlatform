namespace LocalRag.SyncState;

/// <summary>The kinds of admin-triggered commands the ingestion worker can process.</summary>
public enum PendingCommandType
{
    /// <summary>Drop and recreate the Qdrant collection, then clear all sync state.</summary>
    ResetVectorStore = 1,

    /// <summary>Clear sync checkpoints (without touching Qdrant) so everything re-ingests.</summary>
    ReingestFromScratch = 2,
}
