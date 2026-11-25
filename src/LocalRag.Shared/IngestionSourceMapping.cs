namespace LocalRag.Shared;

/// <summary>
/// The kind of content a SQL column or table holds, driving which parser
/// the ingestion pipeline uses.
/// </summary>
public enum IngestionContentKind
{
    PdfBlob,
    WordBlob,
    Url,
    Excel,
    Csv,
    Image
}

/// <summary>
/// Describes how a SQL table/column maps into the ingestion pipeline: where the
/// content lives, what kind of content it is, and how to label citations built
/// from it. Defined in Phase 0 so the shape is stable; persisted/edited via
/// admin UI starting in Phase 8.
/// </summary>
public sealed class IngestionSourceMapping
{
    public required string TableName { get; init; }

    public required string KeyColumn { get; init; }

    /// <summary>Column holding the VARBINARY blob or the URL string, depending on <see cref="ContentKind"/>.</summary>
    public required string SourceColumn { get; init; }

    public required IngestionContentKind ContentKind { get; init; }

    /// <summary>
    /// Template used to build a human-readable citation label, e.g. "{TableName} #{KeyValue}".
    /// Placeholders are resolved by the ingestion pipeline at chunk-build time.
    /// </summary>
    public required string CitationLabelTemplate { get; init; }
}
