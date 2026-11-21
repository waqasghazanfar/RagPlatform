using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

public interface IIngestionWorkItemProcessor
{
    Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default);
}
