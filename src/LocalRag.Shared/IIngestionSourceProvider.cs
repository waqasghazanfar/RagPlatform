using LocalRag.Shared;

namespace LocalRag.Shared;

/// <summary>
/// Supplies the current ingestion source mappings. Backed by the admin settings
/// database (runtime-configurable) with a static-config fallback.
/// </summary>
public interface IIngestionSourceProvider
{
    Task<IReadOnlyList<IngestionSourceMapping>> GetSourcesAsync(CancellationToken cancellationToken = default);
}
