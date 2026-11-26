using LocalRag.Shared;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Thrown when the content bytes are in a format that no registered parser
/// can extract. Derives from <see cref="NotSupportedException"/> so ingestion
/// treats it as a permanent (non-retryable) document failure.
/// </summary>
public sealed class UnsupportedDocumentFormatException : NotSupportedException
{
    public UnsupportedDocumentFormatException(DocumentFormat detectedFormat, IngestionContentKind configuredKind)
        : base($"Content detected as '{detectedFormat}' cannot be parsed (configured content kind '{configuredKind}').")
    {
        DetectedFormat = detectedFormat;
        ConfiguredKind = configuredKind;
    }

    public DocumentFormat DetectedFormat { get; }

    public IngestionContentKind ConfiguredKind { get; }
}
