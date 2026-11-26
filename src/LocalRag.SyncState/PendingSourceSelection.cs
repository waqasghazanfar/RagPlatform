using LocalRag.Shared;

namespace LocalRag.SyncState;

public sealed record PendingSourceSelection(
    string Id,
    IReadOnlyList<IngestionSourceMapping> Sources,
    string ServerName,
    string DatabaseName);
