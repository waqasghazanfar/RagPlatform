using System.Xml;
using ClosedXML.Excel.Exceptions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using LocalRag.Shared;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Fonts;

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
            [IngestionContentKind.Text] = htmlParser,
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
        return Resolve(hint, DocumentFormatDetector.Detect(content));
    }

    /// <summary>
    /// The ingestion entry point: detects the format from the bytes, extracts the text with the
    /// matching parser, and turns encrypted, unreadable or empty content into a
    /// <see cref="DocumentExtractionException"/> with a reason, so no document is silently
    /// "indexed" with zero chunks. Unsupported formats throw <see cref="UnsupportedDocumentFormatException"/>.
    /// </summary>
    public async Task<string> ExtractTextAsync(
        IngestionContentKind hint,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        var sections = await ExtractSectionsAsync(hint, content, cancellationToken).ConfigureAwait(false);
        return string.Join(Environment.NewLine, sections.Select(section => section.Text));
    }

    /// <summary>
    /// Same contract as <see cref="ExtractTextAsync"/>, returning the document's pages or sheets
    /// so chunks can cite them. Sections without letters or digits (blank pages) are dropped.
    /// </summary>
    public async Task<IReadOnlyList<DocumentSection>> ExtractSectionsAsync(
        IngestionContentKind hint,
        byte[] content,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var format = DocumentFormatDetector.Detect(content);
        if (format == DocumentFormat.Ole2 && DocumentFormatDetector.IsEncryptedOfficeDocument(content))
        {
            throw new DocumentExtractionException(
                ExtractionFailureReason.Encrypted, format, hint, "The Office document is password-protected");
        }

        var parser = Resolve(hint, format);
        IReadOnlyList<DocumentSection> sections;
        try
        {
            sections = await parser.ExtractSectionsAsync(content, cancellationToken).ConfigureAwait(false);
        }
        catch (PdfDocumentEncryptedException exception)
        {
            throw new DocumentExtractionException(
                ExtractionFailureReason.Encrypted, format, hint, "The PDF is password-protected", exception);
        }
        catch (Exception exception) when (IsCorruptContent(exception))
        {
            throw new DocumentExtractionException(
                ExtractionFailureReason.Corrupt,
                format,
                hint,
                $"The content could not be read ({exception.GetType().Name})",
                exception);
        }

        var searchable = sections.Where(section => section.Text.Any(char.IsLetterOrDigit)).ToArray();
        if (searchable.Length == 0)
        {
            throw new DocumentExtractionException(
                ExtractionFailureReason.NoExtractableText, format, hint, "No text could be extracted, including by OCR");
        }

        return searchable;
    }

    private IDocumentParser Resolve(IngestionContentKind hint, DocumentFormat format)
    {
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

    // Library exceptions that mean the bytes are malformed; anything else (for example an OCR
    // engine fault) propagates unchanged and is classified by the pipeline.
    private static bool IsCorruptContent(Exception exception) =>
        exception is PdfDocumentFormatException
            or PdfDocumentStackDepthException
            or CorruptCompressedDataException
            or OpenXmlPackageException
            or InvalidMCContentException
            or ClosedXMLException
            or FileFormatException
            or InvalidDataException
            or XmlException
            or FormatException;

    private static bool IsCompatible(IngestionContentKind hint, DocumentFormat format) => hint switch
    {
        IngestionContentKind.PdfBlob => format == DocumentFormat.Pdf,
        IngestionContentKind.WordBlob => format == DocumentFormat.Docx,
        IngestionContentKind.Excel => format == DocumentFormat.Xlsx,
        IngestionContentKind.Csv => format == DocumentFormat.Text,
        IngestionContentKind.Url => format is DocumentFormat.Html or DocumentFormat.Text,
        IngestionContentKind.Text => format is DocumentFormat.Html or DocumentFormat.Text,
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
