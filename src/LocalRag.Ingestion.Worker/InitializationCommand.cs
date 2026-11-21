using LocalRag.Data.VectorStore;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;

namespace LocalRag.Ingestion.Worker;

public sealed class InitializationCommand
{
    private readonly IStateDatabaseInitializer _stateDatabaseInitializer;
    private readonly IVectorStore _vectorStore;
    private readonly ILogger<InitializationCommand> _logger;

    public InitializationCommand(
        IStateDatabaseInitializer stateDatabaseInitializer,
        IVectorStore vectorStore,
        ILogger<InitializationCommand> logger)
    {
        _stateDatabaseInitializer = stateDatabaseInitializer;
        _vectorStore = vectorStore;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Applying shared-state database migrations.");
        await _stateDatabaseInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Ensuring the configured vector-store collection and indexes exist.");
        await _vectorStore.EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Vector-store initialization completed.");
    }
}
