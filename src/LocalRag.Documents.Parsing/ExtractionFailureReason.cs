namespace LocalRag.Documents.Parsing;

/// <summary>Why a document could not be indexed. Every reason is permanent: retrying the same bytes cannot succeed.</summary>
public enum ExtractionFailureReason
{
    /// <summary>The document is password-protected; there is no password store.</summary>
    Encrypted,

    /// <summary>The content claims a supported format but its structure cannot be read.</summary>
    Corrupt,

    /// <summary>Extraction (including OCR) produced no letters or digits, so nothing is searchable.</summary>
    NoExtractableText,
}
