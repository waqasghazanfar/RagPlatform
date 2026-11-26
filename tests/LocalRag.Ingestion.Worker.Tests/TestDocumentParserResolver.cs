using LocalRag.Documents.Parsing;
using Microsoft.Extensions.Logging.Abstractions;

namespace LocalRag.Ingestion.Worker.Tests;

internal static class TestDocumentParserResolver
{
    private static readonly IOcrEngine OcrEngine = new NoOpOcrEngine();

    public static DocumentParserResolver Create() => new(
        new PdfDocumentParser(OcrEngine, NullLogger<PdfDocumentParser>.Instance),
        new WordDocumentParser(),
        new HtmlDocumentParser(),
        new ExcelDocumentParser(),
        new CsvDocumentParser(),
        new ImageDocumentParser(OcrEngine));

    private sealed class NoOpOcrEngine : IOcrEngine
    {
        public Task<OcrResult> ExtractTextAsync(byte[] imageBytes, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new OcrResult(string.Empty, 0));
        }
    }
}
