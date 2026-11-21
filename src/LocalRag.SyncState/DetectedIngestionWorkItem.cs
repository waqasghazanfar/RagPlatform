namespace LocalRag.SyncState;

public sealed record DetectedIngestionWorkItem(
    string MappingId,
    string SourceKey,
    string SourceVersion,
    IngestionWorkOperation Operation);
