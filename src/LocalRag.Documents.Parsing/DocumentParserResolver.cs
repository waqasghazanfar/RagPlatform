using LocalRag.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Resolves the <see cref="IDocumentParser"/> for a given
/// <see cref="IngestionContentKind"/>.
/// </summary>
public sealed class DocumentParserResolver
{
    private readonly IReadOnlyDictionary<IngestionContentKind, IDocumentParser> _parsers;
    private readonly ILogger<DocumentParserResolver> _logger;

    public DocumentParserResolver(
        PdfDocumentParser pdfParser,
        WordDocumentParser wordParser,
        HtmlDocumentParser htmlParser,
        ExcelDocumentParser excelParser,
        CsvDocumentParser csvParser,
        ImageDocumentParser imageParser,
        ILogger<DocumentParserResolver>? logger = null)
    {
        _logger = logger ?? NullLogger<DocumentParserResolver>.Instance;
        _parsers = new Dictionary<IngestionContentKind, IDocumentParser>
        {
            [IngestionContentKind.PdfBlob] = pdfParser,
            [IngestionContentKind.WordBlob] = wordParser,
            [IngestionContentKind.Url] = htmlParser,
            [IngestionContentKind.Excel] = excelParser,
            [IngestionContentKind.Csv] = csvParser,
            [IngestionContentKind.Image] = imageParser,
        };
    }

    public IDocumentParser GetParser(IngestionContentKind kind) =>
        _parsers.TryGetValue(kind, out var parser)
            ? parser
            : throw new NotSupportedException($"No document parser is registered for content kind '{kind}'.");

    /// <summary>
    /// Resolves the parser from the content bytes, using <paramref name="hint"/>
    /// (the mapping's configured kind) when the detected format is compatible.
    /// A clearly different supported format is rerouted with a warning; formats
    /// no parser supports throw <see cref="UnsupportedDocumentFormatException"/>.
    /// </summary>
    public IDocumentParser GetParser(IngestionContentKind hint, byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var format = DocumentFormatDetector.Detect(content);

        if (IsCompatible(hint, format))
        {
            return GetParser(hint);
        }

        var detectedKind = ToContentKind(format);
        if (detectedKind is null)
        {
            throw new UnsupportedDocumentFormatException(format, hint);
        }

        _logger.LogWarning(
            "FormatMismatch: configured content kind {ConfiguredKind} but content detected as {DetectedFormat}; using the {DetectedKind} parser.",
            hint,
            format,
            detectedKind.Value);
        return GetParser(detectedKind.Value);
    }

    private static bool IsCompatible(IngestionContentKind hint, DocumentFormat format) => hint switch
    {
        IngestionContentKind.PdfBlob => format == DocumentFormat.Pdf,
        IngestionContentKind.WordBlob => format == DocumentFormat.Docx,
        IngestionContentKind.Excel => format == DocumentFormat.Xlsx,
        IngestionContentKind.Csv => format == DocumentFormat.Text,
        IngestionContentKind.Url => format is DocumentFormat.Html or DocumentFormat.Text,
        IngestionContentKind.Image => IsImage(format),
        _ => false,
    };

    private static IngestionContentKind? ToContentKind(DocumentFormat format) => format switch
    {
        DocumentFormat.Pdf => IngestionContentKind.PdfBlob,
        DocumentFormat.Docx => IngestionContentKind.WordBlob,
        DocumentFormat.Xlsx => IngestionContentKind.Excel,
        DocumentFormat.Html => IngestionContentKind.Url,
        _ when IsImage(format) => IngestionContentKind.Image,
        _ => null,
    };

    private static bool IsImage(DocumentFormat format) =>
        format is DocumentFormat.Png or DocumentFormat.Jpeg or DocumentFormat.Tiff or DocumentFormat.Bmp or DocumentFormat.Gif;
}
