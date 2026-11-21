namespace LocalRag.Ingestion.Worker;

public sealed record IngestionProcessingResult(bool Succeeded, bool PermanentFailure, string? Error)
{
    public static IngestionProcessingResult Success { get; } = new(true, false, null);
}
