namespace LocalRag.SyncState;

/// <summary>The kinds of admin-triggered commands the ingestion worker can process.</summary>
public enum PendingCommandType
{
    /// <summary>Drop and recreate the Qdrant collection, then clear all sync state.</summary>
    ResetVectorStore = 1,

    /// <summary>Clear sync checkpoints (without touching Qdrant) so everything re-ingests.</summary>
    ReingestFromScratch = 2,

    /// <summary>Apply a staged source selection after explicitly resetting the index.</summary>
    ApplySourceSelection = 3,

    /// <summary>Apply a staged connection after explicitly resetting the index.</summary>
    ApplySqlConnection = 4,
}
