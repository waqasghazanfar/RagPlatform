namespace LocalRag.Shared;

/// <summary>
/// A single chunk of text extracted from a source document, SQL row, or URL,
/// along with the metadata required to embed it, store it in the vector store,
/// and later resolve it back to a <see cref="Citation"/>.
/// </summary>
public sealed class ChunkMetadata
{
    public const int MaximumRecordMetadataBytes = 2048;

    /// <summary>Stable unique identifier for this chunk (used as the vector store point id).</summary>
    public required string ChunkId { get; init; }

    public required CitationSourceType SourceType { get; init; }

    /// <summary>Natural key identifying the origin: SQL row id, document id, or URL.</summary>
    public required string SourceKey { get; init; }

    /// <summary>Stable scope that distinguishes a source mapping when source keys overlap.</summary>
    public string? SourceScope { get; init; }

    /// <summary>Identifies a text or file part within a scoped source record.</summary>
    public string? PartKey { get; init; }

    /// <summary>Token identifying one complete replacement of a record part.</summary>
    public string? ReplacementToken { get; init; }

    /// <summary>Selected source-record fields stored with the chunk.</summary>
    public IReadOnlyDictionary<string, string>? Record { get; init; }

    /// <summary>Version of the source content used to produce this chunk.</summary>
    public string? SourceVersion { get; init; }

    /// <summary>Page number (documents) or byte/char offset within the source, if applicable.</summary>
    public int? Position { get; init; }

    /// <summary>Extracted chunk text, without any embedding-only record header.</summary>
    public required string Text { get; init; }

    /// <summary>Human-readable label for citations (e.g., "Invoice #1023", "Policy.pdf, page 3").</summary>
    public required string Label { get; init; }

    /// <summary>
    /// Web address that opens the source when it is not the <see cref="SourceKey"/>, for example the
    /// resolved URL of a file linked from a SQL record (whose source key is the record key).
    /// </summary>
    public string? Url { get; init; }
}
