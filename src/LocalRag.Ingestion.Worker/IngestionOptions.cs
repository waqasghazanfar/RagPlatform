using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Configuration for the ingestion worker: Ollama endpoint/model, SQLite sync-state
/// connection string, poll/retry settings, and the list of source mappings.
/// </summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";
    public const int DefaultEmbeddingBatchSize = 32;
    public const int MaximumEmbeddingBatchSize = 256;
    public const int DefaultUrlMaxChecksPerCycle = 100;
    public const int MaximumUrlChecksPerCycle = 1000;
    public const long DefaultMaxUrlResponseBytes = 20 * 1024 * 1024;
    public const long MaximumUrlResponseBytes = 100 * 1024 * 1024;

    public string OllamaEndpoint { get; init; } = "http://localhost:11434";

    public string EmbeddingModel { get; init; } = "nomic-embed-text";

    public string SyncStateConnectionString { get; init; } = "Data Source=localrag-sync.db";

    /// <summary>Directory for the ASP.NET Data Protection key ring (shared between web and worker).</summary>
    public string DataProtectionKeysPath { get; init; } = "";

    /// <summary>Interval between ingestion poll cycles.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum attempts per ingestion cycle before giving up (transient failures).</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>Initial retry delay (doubles on each retry).</summary>
    public TimeSpan RetryInitialDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Maximum change-tracking rows fetched per SQL page.</summary>
    public int ChangePageSize { get; init; } = 500;

    /// <summary>Maximum chunks sent to the embedding model in one request.</summary>
    public int EmbeddingBatchSize { get; init; } = DefaultEmbeddingBatchSize;

    /// <summary>Minimum interval between checks of each URL.</summary>
    public TimeSpan UrlRecheckInterval { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Maximum URLs checked in one ingestion cycle.</summary>
    public int UrlMaxChecksPerCycle { get; init; } = DefaultUrlMaxChecksPerCycle;

    /// <summary>Maximum response body size accepted from a URL.</summary>
    public long MaxUrlResponseBytes { get; init; } = DefaultMaxUrlResponseBytes;

    public IReadOnlyList<IngestionSourceMapping> Sources { get; init; } = Array.Empty<IngestionSourceMapping>();
}

