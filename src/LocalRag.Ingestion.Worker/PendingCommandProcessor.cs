using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Consumes admin-queued <see cref="PendingCommand"/>s: reset the vector store
/// (drop/recreate Qdrant + clear sync state) or re-ingest from scratch (clear
/// sync checkpoints).
/// </summary>
public sealed class PendingCommandProcessor
{
    private readonly IPendingCommandStore _commands;
    private readonly IVectorStore _vectorStore;
    private readonly ISyncStateStore _syncState;
    private readonly ILogger<PendingCommandProcessor> _logger;

    public PendingCommandProcessor(
        IPendingCommandStore commands,
        IVectorStore vectorStore,
        ISyncStateStore syncState,
        ILogger<PendingCommandProcessor> logger)
    {
        _commands = commands;
        _vectorStore = vectorStore;
        _syncState = syncState;
        _logger = logger;
    }

    public async Task ProcessAsync(CancellationToken cancellationToken = default)
    {
        var pending = await _commands.GetPendingAsync(cancellationToken).ConfigureAwait(false);

        foreach (var command in pending)
        {
            try
            {
                await HandleAsync(command, cancellationToken).ConfigureAwait(false);
                await _commands.MarkProcessedAsync(command.Id, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Leave unprocessed so it is retried next cycle.
                _logger.LogError(ex, "Failed to process pending command {Id} ({Type}).", command.Id, command.Type);
            }
        }
    }

    private async Task HandleAsync(PendingCommand command, CancellationToken cancellationToken)
    {
        switch (command.Type)
        {
            case PendingCommandType.ResetVectorStore:
                await _vectorStore.DeleteCollectionAsync(cancellationToken).ConfigureAwait(false);
                await _vectorStore.EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
                await _syncState.ClearAllAsync(cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Reset vector store completed.");
                break;

            case PendingCommandType.ReingestFromScratch:
                await ReingestAsync(command.Payload, cancellationToken).ConfigureAwait(false);
                break;
        }
    }

    private async Task ReingestAsync(string? payload, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            await _syncState.ClearAllAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("Cleared all sync checkpoints for full re-ingest.");
            return;
        }

        throw new NotSupportedException("Re-ingestion of selected mappings is not yet supported; the command remains pending.");
    }
}
