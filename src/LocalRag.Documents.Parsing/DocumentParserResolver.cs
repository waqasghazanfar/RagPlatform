using LocalRag.Shared;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Resolves the <see cref="IDocumentParser"/> for a given
/// <see cref="IngestionContentKind"/>.
/// </summary>
public sealed class DocumentParserResolver
{
    private readonly IReadOnlyDictionary<IngestionContentKind, IDocumentParser> _parsers;

    public DocumentParserResolver(
        PdfDocumentParser pdfParser,
        WordDocumentParser wordParser,
        HtmlDocumentParser htmlParser,
        ExcelDocumentParser excelParser,
        CsvDocumentParser csvParser,
        ImageDocumentParser imageParser)
    {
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
}
