namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Manually-invokable ingestion entry point. Runs both pipelines once over the
/// configured sources (no scheduling in Phase 6; scheduling arrives in Phase 7).
/// </summary>
public interface IIngestionRunner
{
    Task RunOnceAsync(CancellationToken cancellationToken = default);
}
