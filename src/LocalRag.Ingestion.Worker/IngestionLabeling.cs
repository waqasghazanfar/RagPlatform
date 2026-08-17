using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>Builds human-readable citation labels from a source mapping and a row key.</summary>
public static class IngestionLabeling
{
    public static string BuildLabel(IngestionSourceMapping mapping, string key) =>
        mapping.CitationLabelTemplate
            .Replace("{TableName}", mapping.TableName)
            .Replace("{KeyValue}", key);
}
