using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

public sealed class RoutedIngestionWorkItemProcessor(
    BlobIngestionPipeline blobPipeline,
    UrlIngestionPipeline urlPipeline,
    FileLinkIngestionPipeline fileLinkPipeline,
    SqlRecordIngestionPipeline recordPipeline) : IIngestionWorkItemProcessor
{
    public Task<IngestionProcessingResult> ProcessQueuedAsync(
        IngestionSourceMapping mapping,
        IngestionWorkItem workItem,
        CancellationToken cancellationToken = default) =>
        mapping.ContentKind switch
        {
            IngestionContentKind.Url => urlPipeline.ProcessQueuedAsync(mapping, workItem, cancellationToken),
            IngestionContentKind.FileLink => fileLinkPipeline.ProcessQueuedAsync(mapping, workItem, cancellationToken),
            IngestionContentKind.SqlRecord => recordPipeline.ProcessQueuedAsync(mapping, workItem, cancellationToken),
            _ => blobPipeline.ProcessQueuedAsync(mapping, workItem, cancellationToken),
        };
}
