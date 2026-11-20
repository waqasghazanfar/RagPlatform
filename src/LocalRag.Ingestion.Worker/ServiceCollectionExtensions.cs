using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// DI registration for the ingestion worker. Registers the SQL repository, sync
/// state, document parsing, vector store, the Ollama embedder, and the pipelines
/// + runner. Uses its own lightweight Ollama HTTP client (no Semantic Kernel).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIngestion(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(IngestionOptions.SectionName);
        services.Configure<IngestionOptions>(section);

        var options = section.Get<IngestionOptions>() ?? new IngestionOptions();

        services.AddSqlRepository(configuration);
        services.AddSyncState(options.SyncStateConnectionString, options.DataProtectionKeysPath);
        services.AddDocumentParsing();
        services.AddVectorStore(configuration);

        services.AddSingleton<HttpClient>();
        services.AddSingleton<ITextEmbedder>(sp =>
            new OllamaTextEmbedder(
                sp.GetRequiredService<HttpClient>(),
                options.OllamaEndpoint,
                options.EmbeddingModel));

        services.AddSingleton<ChunkEmbedder>(sp => new ChunkEmbedder(
            sp.GetRequiredService<TextChunker>(),
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IVectorStore>(),
            options.EmbeddingBatchSize));
        services.AddSingleton<BlobIngestionPipeline>();
        services.AddSingleton<UrlIngestionPipeline>();
        services.AddSingleton<PendingCommandProcessor>();

        services.AddSingleton<IIngestionSourceProvider>(sp => new DbIngestionSourceProvider(
            sp.GetRequiredService<IAdminSettingsStore>(),
            options.Sources));

        services.AddSingleton<IIngestionRunner, IngestionRunner>();

        return services;
    }
}
