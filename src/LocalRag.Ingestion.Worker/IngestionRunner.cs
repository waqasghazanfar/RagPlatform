using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>Default <see cref="IIngestionRunner"/>: runs each source's pipeline once.</summary>
public sealed class IngestionRunner : IIngestionRunner
{
    private readonly IReadOnlyList<IngestionSourceMapping> _sources;
    private readonly BlobIngestionPipeline _blobPipeline;
    private readonly UrlIngestionPipeline _urlPipeline;
    private readonly ISyncStateStore _syncState;

    public IngestionRunner(
        IOptions<IngestionOptions> options,
        BlobIngestionPipeline blobPipeline,
        UrlIngestionPipeline urlPipeline,
        ISyncStateStore syncState)
    {
        _sources = options.Value.Sources;
        _blobPipeline = blobPipeline;
        _urlPipeline = urlPipeline;
        _syncState = syncState;
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _syncState.EnsureCreatedAsync(cancellationToken).ConfigureAwait(false);

        foreach (var source in _sources)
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
