using LocalRag.Shared;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Thrown when a document in a recognised format cannot be indexed. Ingestion records it as a
/// permanent failure; the message starts with the <see cref="Reason"/> so the stored error is
/// self-explanatory.
/// </summary>
public sealed class DocumentExtractionException : Exception
{
    public DocumentExtractionException(
        ExtractionFailureReason reason,
        DocumentFormat detectedFormat,
        IngestionContentKind configuredKind,
        string detail,
        Exception? innerException = null)
        : base($"{reason}: {detail} (detected format '{detectedFormat}', configured content kind '{configuredKind}').", innerException)
    {
        Reason = reason;
        DetectedFormat = detectedFormat;
        ConfiguredKind = configuredKind;
    }

    public ExtractionFailureReason Reason { get; }

    public DocumentFormat DetectedFormat { get; }

    public IngestionContentKind ConfiguredKind { get; }
}
