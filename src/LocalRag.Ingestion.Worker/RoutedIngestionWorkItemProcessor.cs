using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

public sealed class RoutedIngestionWorkItemProcessor(
    BlobIngestionPipeline blobPipeline,
    UrlIngestionPipeline urlPipeline) : IIngestionWorkItemProcessor
{
    public Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default) =>
        mapping.ContentKind == IngestionContentKind.Url
            ? urlPipeline.ProcessQueuedAsync(mapping, workItem, cancellationToken)
            : blobPipeline.ProcessQueuedAsync(mapping, workItem, cancellationToken);
}
