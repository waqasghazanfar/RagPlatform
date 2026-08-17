namespace LocalRag.Shared;

/// <summary>
/// Source type a citation can point back to.
/// </summary>
public enum CitationSourceType
{
    SqlRow,
    Document,
    Url
}

/// <summary>
/// A resolvable reference back to the original source of a piece of information
/// used to answer a user's question.
/// </summary>
public sealed class Citation
{
    public required CitationSourceType SourceType { get; init; }

    /// <summary>Human-readable label shown in the UI (e.g., "Invoice #1023", "Policy.pdf, page 3").</summary>
    public required string Label { get; init; }

    /// <summary>Resolvable reference: row id, doc chunk id, or URL depending on <see cref="SourceType"/>.</summary>
    public required string Reference { get; init; }
}
