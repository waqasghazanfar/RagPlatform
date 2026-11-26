namespace LocalRag.Documents.Parsing;

/// <summary>Extracts text from standalone image files (PNG/JPEG/etc.) using Tesseract OCR.</summary>
public sealed class ImageDocumentParser : IDocumentParser
{
    private readonly IOcrEngine _ocrEngine;

    public ImageDocumentParser(IOcrEngine ocrEngine)
    {
        _ocrEngine = ocrEngine;
    }

    public async Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var result = await _ocrEngine.ExtractTextAsync(content, cancellationToken).ConfigureAwait(false);
        return result.Text;
    }

    public async Task<IReadOnlyList<DocumentSection>> ExtractSectionsAsync(byte[] content, CancellationToken cancellationToken = default) =>
        [new DocumentSection(await ExtractTextAsync(content, cancellationToken).ConfigureAwait(false), FromOcr: true)];
}
