using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Configuration for the ingestion worker: Ollama endpoint/model, SQLite sync-state
/// connection string, and the list of source mappings (table/column -> content kind).
/// </summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";

    public string OllamaEndpoint { get; init; } = "http://localhost:11434";

    public string EmbeddingModel { get; init; } = "nomic-embed-text";

    public string SyncStateConnectionString { get; init; } = "Data Source=localrag-sync.db";

    public IReadOnlyList<IngestionSourceMapping> Sources { get; init; } = Array.Empty<IngestionSourceMapping>();
}
