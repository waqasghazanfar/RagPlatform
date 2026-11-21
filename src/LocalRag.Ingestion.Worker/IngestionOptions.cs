using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Configuration for the ingestion worker: Ollama endpoint/model, polling and retry
/// settings, and the list of source mappings. Shared state uses the State configuration section.
/// </summary>
public sealed class IngestionOptions
{
    public const string SectionName = "Ingestion";
    public const int DefaultEmbeddingBatchSize = 32;
    public const int MaximumEmbeddingBatchSize = 256;
    public const int DefaultSnapshotRowsPerMinute = 1000;
    public const int MaximumSnapshotRowsPerMinute = 1_000_000;
    public const int DefaultQueueClaimBatchSize = 10;
    public const int MaximumQueueClaimBatchSize = 100;
    public const int DefaultUrlMaxChecksPerCycle = 100;
    public const int MaximumUrlChecksPerCycle = 1000;
    public const long DefaultMaxUrlResponseBytes = 20 * 1024 * 1024;
    public const long MaximumUrlResponseBytes = 100 * 1024 * 1024;

    public IngestionWorkerRole Role { get; init; } = IngestionWorkerRole.All;

    public string OllamaEndpoint { get; init; } = "http://localhost:11434";

    public string EmbeddingModel { get; init; } = "nomic-embed-text";

    /// <summary>Interval between ingestion poll cycles.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum attempts per ingestion cycle before giving up (transient failures).</summary>
    public int MaxAttempts { get; init; } = 3;

    /// <summary>Initial retry delay (doubles on each retry).</summary>
    public TimeSpan RetryInitialDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Maximum change-tracking rows fetched per SQL page.</summary>
    public int ChangePageSize { get; init; } = 500;

    /// <summary>Maximum source keys enqueued per minute during a full snapshot.</summary>
    public int SnapshotRowsPerMinute { get; init; } = DefaultSnapshotRowsPerMinute;

    /// <summary>Maximum chunks sent to the embedding model in one request.</summary>
    public int EmbeddingBatchSize { get; init; } = DefaultEmbeddingBatchSize;

    /// <summary>Maximum number of queue work items claimed in one processor cycle.</summary>
    public int QueueClaimBatchSize { get; init; } = DefaultQueueClaimBatchSize;

    /// <summary>How long a processor claim remains valid before another worker can recover it.</summary>
    public TimeSpan QueueClaimDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Maximum attempts for each document before it is dead-lettered.</summary>
    public int MaxDocumentAttempts { get; init; } = 3;

    /// <summary>Minimum interval between checks of each URL.</summary>
    public TimeSpan UrlRecheckInterval { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Maximum URLs checked in one ingestion cycle.</summary>
    public int UrlMaxChecksPerCycle { get; init; } = DefaultUrlMaxChecksPerCycle;

    /// <summary>Maximum response body size accepted from a URL.</summary>
    public long MaxUrlResponseBytes { get; init; } = DefaultMaxUrlResponseBytes;

    public IReadOnlyList<IngestionSourceMapping> Sources { get; init; } = Array.Empty<IngestionSourceMapping>();
}

