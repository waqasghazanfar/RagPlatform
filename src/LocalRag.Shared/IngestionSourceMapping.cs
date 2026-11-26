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
    Image,

    /// <summary>A text, HTML or XML column (char, nchar, varchar, nvarchar, text, ntext or xml); markup is stripped.</summary>
    Text,

    /// <summary>
    /// A string column holding a file path or link (relative path, backslash or prefixed network path, or URL),
    /// resolved against the configured file source named by <see cref="IngestionSourceMapping.FileSource"/> and
    /// downloaded over HTTP(S). The file's format is detected from its content.
    /// </summary>
    FileLink,

    /// <summary>A SQL record assembled from several selected scalar columns.</summary>
    SqlRecord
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

    /// <summary>Column holding the VARBINARY blob, the URL string or the text, depending on <see cref="ContentKind"/>.</summary>
    public required string SourceColumn { get; init; }

    public required IngestionContentKind ContentKind { get; init; }

    /// <summary>
    /// Template used to build a human-readable citation label, e.g. "{TableName} #{KeyValue}".
    /// Placeholders are resolved by the ingestion pipeline at chunk-build time; file-link mappings
    /// also support <c>{FileName}</c>.
    /// </summary>
    public required string CitationLabelTemplate { get; init; }

    /// <summary>
    /// For <see cref="IngestionContentKind.FileLink"/> mappings: the id of the <c>Ingestion:FileSources</c>
    /// entry (base URL, allowed hosts, authentication) that resolves and downloads the linked files.
    /// </summary>
    public string? FileSource { get; init; }

    /// <summary>Catalog-selected fields for a <see cref="IngestionContentKind.SqlRecord"/> mapping.</summary>
    public IReadOnlyList<string> RecordColumns { get; init; } = Array.Empty<string>();

    /// <summary>Selected scalar fields stored as record metadata and available to templates.</summary>
    public IReadOnlyList<string> RecordMetadataColumns { get; init; } = Array.Empty<string>();

    /// <summary>File-link columns and the configured source used to resolve each link.</summary>
    public IReadOnlyList<SqlRecordFileColumn> RecordFileColumns { get; init; } = Array.Empty<SqlRecordFileColumn>();

    /// <summary>Optional embedding-only header template with mapped-column placeholders.</summary>
    public string? RecordHeaderTemplate { get; init; }

    public string? SchemaName { get; init; }

    public string? ObjectName { get; init; }

    public string? RecordKeyColumn { get; init; }

    /// <summary>Catalog primary-key columns, in column order, for encoded record keys.</summary>
    public IReadOnlyList<string> RecordKeyColumns { get; init; } = Array.Empty<string>();

    /// <summary>Use content identities and full scans when a table has no suitable primary key.</summary>
    public bool IsKeylessRecord { get; init; }

    public IReadOnlyList<string> GetRecordReadColumns()
    {
        if (RecordFileColumns.Any(binding => string.IsNullOrWhiteSpace(binding.Column) || string.IsNullOrWhiteSpace(binding.FileSource)) ||
            RecordFileColumns.Select(binding => binding.Column).Distinct(StringComparer.Ordinal).Count() != RecordFileColumns.Count)
        {
            throw new InvalidOperationException("Each SQL record file column must have a unique column name and a file source.");
        }

        var columns = RecordColumns.Concat(RecordMetadataColumns).Concat(RecordFileColumns.Select(binding => binding.Column))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        if (columns.Length is < 1 or > 1024)
        {
            throw new InvalidOperationException("SQL record mappings must read between 1 and 1024 distinct columns.");
        }

        return columns;
    }
}

public sealed class SqlRecordFileColumn
{
    public required string Column { get; init; }

    public required string FileSource { get; init; }
}
