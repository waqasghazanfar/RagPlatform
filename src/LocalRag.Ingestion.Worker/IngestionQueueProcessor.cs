using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

public sealed class IngestionQueueProcessor : IIngestionRunner
{
    private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromMinutes(15);
    private readonly IIngestionSourceProvider _sources;
    private readonly IIngestionQueue _queue;
    private readonly IIngestionProcessorLock _processorLock;
    private readonly IIngestionWorkItemProcessor _workItemProcessor;
    private readonly IngestionOptions _options;
    private readonly ILogger<IngestionQueueProcessor> _logger;
    private readonly IIngestionLifecycleLock? _lifecycleLock;
    private readonly IPendingCommandStore? _commands;
    private readonly IIndexGenerationStore? _indexGenerations;
    private readonly IndexGenerationContext? _generationContext;
    private readonly WorkerActivity? _activity;

    public IngestionQueueProcessor(
        IIngestionSourceProvider sources,
        IIngestionQueue queue,
        IIngestionProcessorLock processorLock,
        IIngestionWorkItemProcessor workItemProcessor,
        IOptions<IngestionOptions> options,
        ILogger<IngestionQueueProcessor> logger,
        IIngestionLifecycleLock? lifecycleLock = null,
        IPendingCommandStore? commands = null,
        IIndexGenerationStore? indexGenerations = null,
        IndexGenerationContext? generationContext = null,
        WorkerActivity? activity = null)
    {
        _activity = activity;
        _sources = sources;
        _queue = queue;
        _processorLock = processorLock;
        _workItemProcessor = workItemProcessor;
        _options = options.Value;
        _logger = logger;
        _lifecycleLock = lifecycleLock;
        _commands = commands;
        _indexGenerations = indexGenerations;
        _generationContext = generationContext;
        if (_options.QueueClaimBatchSize is < 1 or > IngestionOptions.MaximumQueueClaimBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                $"Ingestion:QueueClaimBatchSize must be between 1 and {IngestionOptions.MaximumQueueClaimBatchSize}.");
        }

        if (_options.QueueClaimDuration <= TimeSpan.Zero || _options.QueueClaimDuration > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Ingestion:QueueClaimDuration must be positive and no longer than one hour.");
        }

        if (_options.MaxDocumentAttempts is < 1 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Ingestion:MaxDocumentAttempts must be between 1 and 10.");
        }
    }

    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await using var lifecycle = _lifecycleLock is null
            ? null
            : await _lifecycleLock.TryAcquireWorkAsync(cancellationToken).ConfigureAwait(false);
        if (_lifecycleLock is not null && lifecycle is null)
        {
            _logger.LogDebug("The ingestion lifecycle is locked for reset.");
            return;
        }

        using var generationScope = await EnterGenerationAsync(cancellationToken).ConfigureAwait(false);
        if (_commands is not null && (await _commands.GetPendingAsync(cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            _activity?.Report("Waiting for a pending admin command before processing the queue");
            _logger.LogInformation("Deferring queue processing while an administrative command is pending.");
            return;
        }

        _activity?.Report("Checking the ingestion queue for work");
        var claims = await _queue.ClaimAsync(
            _options.QueueClaimBatchSize,
            _options.QueueClaimDuration,
            cancellationToken).ConfigureAwait(false);
        if (claims.Count == 0)
        {
            return;
        }

        var sources = await _sources.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
        var mappings = sources.ToDictionary(mapping => mapping.TableName, StringComparer.OrdinalIgnoreCase);
        var position = 0;
        foreach (var item in claims)
        {
            cancellationToken.ThrowIfCancellationRequested();
            position++;
            _activity?.Report($"Indexing queued item {position:N0} of {claims.Count:N0} from {item.MappingId}");
            await ProcessAsync(item, mappings, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<IDisposable?> EnterGenerationAsync(CancellationToken cancellationToken)
    {
        if (_indexGenerations is null || _generationContext is null)
        {
            if (_lifecycleLock is not null)
            {
                throw new InvalidOperationException("The ingestion index-generation services are not registered.");
            }

            return null;
        }

        var generation = await _indexGenerations.GetCurrentAsync(cancellationToken).ConfigureAwait(false);
        return _generationContext.Enter(generation);
    }

    private async Task ProcessAsync(
        IngestionWorkItem item,
        IReadOnlyDictionary<string, IngestionSourceMapping> mappings,
        CancellationToken cancellationToken)
    {
        if (item.ClaimToken is not { } claimToken)
        {
            throw new InvalidOperationException($"Claimed work item {item.Id} has no fencing token.");
        }

        if (!mappings.TryGetValue(item.MappingId, out var mapping))
        {
            await DeadLetterAsync(item, claimToken, $"No source mapping named '{item.MappingId}' is currently configured.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        IAsyncDisposable processorLock;
        using (var lockWait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            lockWait.CancelAfter(_options.QueueClaimDuration);
            try
            {
                processorLock = await _processorLock.AcquireAsync(
                    item.MappingId,
                    item.SourceKey,
                    lockWait.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(
                    "Work item {WorkItemId} did not acquire its source lock before the claim lease elapsed.",
                    item.Id);
                return;
            }
        }

        await using var heldProcessorLock = processorLock;
        if (!await _queue.IsClaimCurrentAsync(item.Id, claimToken, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Skipping work item {WorkItemId} because its claim expired while waiting for the source lock.",
                item.Id);
            return;
        }

        IngestionProcessingResult result;
        try
        {
            result = await _workItemProcessor.ProcessQueuedAsync(mapping, item, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Queue processing failed for work item {WorkItemId}.", item.Id);
            await RetryAsync(item, claimToken, $"{exception.GetType().Name}: {exception.Message}", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (result.Succeeded)
        {
            if (!await _queue.CompleteAsync(item.Id, claimToken, cancellationToken).ConfigureAwait(false))
            {
                _logger.LogWarning("The claim for work item {WorkItemId} expired before completion.", item.Id);
            }

            return;
        }

        if (result.PermanentFailure)
        {
            await DeadLetterAsync(item, claimToken, result.Error ?? "Permanent document ingestion failure.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await RetryAsync(item, claimToken, result.Error ?? "Document ingestion failed.", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RetryAsync(
        IngestionWorkItem item,
        Guid claimToken,
        string error,
        CancellationToken cancellationToken)
    {
        var exponent = Math.Min(Math.Max(item.Attempts - 1, 0), 16);
        var delaySeconds = Math.Min(
            MaximumRetryDelay.TotalSeconds,
            _options.RetryInitialDelay.TotalSeconds * Math.Pow(2, exponent));
        var retryAt = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
        if (!await _queue.RetryAsync(
                item.Id,
                claimToken,
                error,
                retryAt,
                _options.MaxDocumentAttempts,
                cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning("The claim for work item {WorkItemId} expired before retry could be scheduled.", item.Id);
        }
    }

    private async Task DeadLetterAsync(
        IngestionWorkItem item,
        Guid claimToken,
        string error,
        CancellationToken cancellationToken)
    {
        if (!await _queue.DeadLetterAsync(item.Id, claimToken, error, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning("The claim for work item {WorkItemId} expired before dead-lettering.", item.Id);
        }
        else
        {
            LocalRagTelemetry.RecordDocumentFailed();
        }
    }
}
