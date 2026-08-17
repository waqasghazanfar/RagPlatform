using LocalRag.Shared;
using LocalRag.SyncState;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Default <see cref="IIngestionRunner"/>: processes pending admin commands, then
/// runs each configured source's pipeline once.
/// </summary>
public sealed class IngestionRunner : IIngestionRunner
{
    private readonly IIngestionSourceProvider _sources;
    private readonly BlobIngestionPipeline _blobPipeline;
    private readonly UrlIngestionPipeline _urlPipeline;
    private readonly ISyncStateStore _syncState;
    private readonly PendingCommandProcessor _commandProcessor;

    public IngestionRunner(
        IIngestionSourceProvider sources,
        BlobIngestionPipeline blobPipeline,
        UrlIngestionPipeline urlPipeline,
        ISyncStateStore syncState,
        PendingCommandProcessor commandProcessor)
    {
        _sources = sources;
        _blobPipeline = blobPipeline;
        _urlPipeline = urlPipeline;
        _syncState = syncState;
        _commandProcessor = commandProcessor;
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _syncState.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);
        await _commandProcessor.ProcessAsync(cancellationToken).ConfigureAwait(false);

        var sources = await _sources.GetSourcesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var source in sources)
        {
            if (source.ContentKind == IngestionContentKind.Url)
            {
                await _urlPipeline.RunAsync(source, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _blobPipeline.RunAsync(source, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
