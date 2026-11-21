using LocalRag.Data.VectorStore;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

public sealed class InitializationCommand
{
    private const string DimensionProbe = "LocalRag embedding dimension validation";
    private readonly IStateDatabaseInitializer _stateDatabaseInitializer;
    private readonly IVectorStore _vectorStore;
    private readonly ITextEmbedder _embedder;
    private readonly IngestionOptions _ingestionOptions;
    private readonly VectorStoreOptions _vectorStoreOptions;
    private readonly ILogger<InitializationCommand> _logger;

    public InitializationCommand(
        IStateDatabaseInitializer stateDatabaseInitializer,
        IVectorStore vectorStore,
        ITextEmbedder embedder,
        IOptions<IngestionOptions> ingestionOptions,
        IOptions<VectorStoreOptions> vectorStoreOptions,
        ILogger<InitializationCommand> logger)
    {
        _stateDatabaseInitializer = stateDatabaseInitializer;
        _vectorStore = vectorStore;
        _embedder = embedder;
        _ingestionOptions = ingestionOptions.Value;
        _vectorStoreOptions = vectorStoreOptions.Value;
        _logger = logger;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Validating vector size {VectorSize} against embedding model {EmbeddingModel}.",
            _vectorStoreOptions.VectorSize,
            _ingestionOptions.EmbeddingModel);
        var embeddings = await _embedder.EmbedAsync([DimensionProbe], cancellationToken).ConfigureAwait(false);
        if (embeddings.Count != 1 || embeddings[0].Length == 0)
        {
            throw new InvalidOperationException(
                $"Embedding model '{_ingestionOptions.EmbeddingModel}' returned no single non-empty vector during vector-size validation.");
        }

        if ((ulong)embeddings[0].Length != _vectorStoreOptions.VectorSize)
        {
            throw new InvalidOperationException(
                $"Embedding model '{_ingestionOptions.EmbeddingModel}' returned {embeddings[0].Length} dimensions, but VectorStore:VectorSize is configured as {_vectorStoreOptions.VectorSize}.");
        }

        _logger.LogInformation("Embedding model vector size matches the configured vector store.");
        _logger.LogInformation("Applying shared-state database migrations.");
        await _stateDatabaseInitializer.InitializeAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Ensuring the configured vector-store collection and indexes exist.");
        await _vectorStore.EnsureCollectionAsync(cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Vector-store initialization completed.");
    }
}
