using System.ClientModel;
using Grpc.Core;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;

namespace LocalRag.Ingestion.Worker;

public sealed class UploadedDocumentRunner(
    IUploadedDocumentStore documents,
    IIngestionLifecycleLock lifecycleLock,
    IIngestionProcessorLock processorLock,
    IPendingCommandStore commands,
    IIndexGenerationStore generations,
    IndexGenerationContext generationContext,
    DocumentParserResolver parsers,
    ChunkEmbedder embedder,
    ILogger<UploadedDocumentRunner> logger) : IIngestionRunner
{
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var lifecycle = await lifecycleLock.TryAcquireWorkAsync(cancellationToken).ConfigureAwait(false);
        if (lifecycle is null || (await commands.GetPendingAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return;
        }

        var generation = await generations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        using var generationScope = generationContext.Enter(generation);
        var ids = await documents.GetWorkIdsAsync(generation, cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
        {
            await using var held = await processorLock.AcquireAsync(
                IUploadedDocumentStore.SourceScope, id.ToString("N"), cancellationToken).ConfigureAwait(false);
            var document = await documents.GetAsync(id, cancellationToken).ConfigureAwait(false);
            if (document is null || document.Status == UploadedDocumentStatus.Failed ||
                (document.Status == UploadedDocumentStatus.Indexed && document.IndexedGeneration == generation))
            {
                continue;
            }

            var key = id.ToString("N");
            if (document.Status == UploadedDocumentStatus.Deleting)
            {
                await embedder.DeleteBySourceAsync(key, cancellationToken, IUploadedDocumentStore.SourceScope).ConfigureAwait(false);
                await documents.CompleteDeletionAsync(id, cancellationToken).ConfigureAwait(false);
                continue;
            }

            try
            {
                var sections = await parsers.ExtractSectionsAsync(
                    document.ContentKind, document.Content, cancellationToken).ConfigureAwait(false);
                await embedder.IngestAsync(
                    $"uploaded-{key}", key, CitationSourceType.Document,
                    $"Important document: {document.FileName}", "1", sections, cancellationToken,
                    sourceScope: IUploadedDocumentStore.SourceScope,
                    url: $"documents/{key}",
                    partKey: "document",
                    record: new Dictionary<string, string> { ["documentClass"] = "important" }).ConfigureAwait(false);
                await documents.MarkIndexedAsync(id, generation, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is DocumentExtractionException or UnsupportedDocumentFormatException or IOException or
                HttpRequestException or ClientResultException or RpcException or TimeoutException or InvalidOperationException ||
                (exception is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                logger.LogWarning(exception, "Failed to index uploaded document {DocumentId}.", id);
                await embedder.DeleteBySourceAsync(key, cancellationToken, IUploadedDocumentStore.SourceScope).ConfigureAwait(false);
                await documents.MarkFailedAsync(id, $"{exception.GetType().Name}: {exception.Message}", cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }
}
