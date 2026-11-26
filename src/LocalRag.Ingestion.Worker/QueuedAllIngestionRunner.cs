namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Single-process <see cref="IIngestionRunner"/> for the <c>All</c> role. Each cycle runs
/// pending admin commands, then the detector (enqueue changes), then the queue processor,
/// so a single host uses exactly the same durable queue path as split deployments.
/// </summary>
/// <remarks>
/// Admin commands run only in this role: running them from several concurrent processors
/// could race on a vector-store reset.
/// </remarks>
public sealed class QueuedAllIngestionRunner : IIngestionRunner
{
    private readonly IReadOnlyList<Func<CancellationToken, Task>> _steps;

    public QueuedAllIngestionRunner(
        PendingCommandProcessor commandProcessor,
        IngestionDetectorRunner detector,
        IngestionQueueProcessor processor,
        UploadedDocumentRunner uploadedDocuments)
        : this(
            commandProcessor.ProcessAsync,
            uploadedDocuments.RunOnceAsync,
            detector.RunOnceAsync,
            processor.RunOnceAsync)
    {
    }

    /// <summary>Creates a runner from explicit cycle steps, run in the given order.</summary>
    public QueuedAllIngestionRunner(params Func<CancellationToken, Task>[] steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        _steps = steps;
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        foreach (var step in _steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await step(cancellationToken).ConfigureAwait(false);
        }
    }
}
