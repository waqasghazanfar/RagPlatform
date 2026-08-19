using System.Text;
using Microsoft.Extensions.Logging;
using PDFtoImage;
using SkiaSharp;
using UglyToad.PdfPig;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Extracts text from PDF documents using PdfPig. Falls back to Tesseract OCR
/// for pages with no extractable native text layer that contain embedded
/// images (i.e., scanned or handwritten pages): the page is rasterized to a
/// PNG via PDFtoImage and passed to <see cref="TesseractOcrEngine"/>.
/// </summary>
public sealed class PdfDocumentParser : IDocumentParser
{
    private readonly TesseractOcrEngine _ocrEngine;
    private readonly ILogger<PdfDocumentParser> _logger;

    public PdfDocumentParser(TesseractOcrEngine ocrEngine, ILogger<PdfDocumentParser> logger)
    {
        _ocrEngine = ocrEngine;
        _logger = logger;
    }

    public async Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();

        using (var document = PdfDocument.Open(content))
        {
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(page.Text))
                {
                    text.AppendLine(page.Text);
                    continue;
                }

                if (page.NumberOfImages == 0)
                {
                    continue; // genuinely blank page, nothing to OCR
                }

                _logger.LogInformation(
                    "Page {PageNumber} has no native text layer; falling back to OCR.", page.Number);

                var ocrResult = await RunOcrOnPageAsync(content, page.Number, cancellationToken).ConfigureAwait(false);

                _logger.LogInformation(
                    "OCR for page {PageNumber} completed with mean confidence {Confidence:P0}.",
                    page.Number, ocrResult.Confidence);

                text.AppendLine(ocrResult.Text);
            }
        }

        return text.ToString();
    }

    private async Task<OcrResult> RunOcrOnPageAsync(byte[] pdfContent, int pageNumber, CancellationToken cancellationToken)
    {
        // PDFtoImage pages are 0-indexed; PdfPig page numbers are 1-indexed.
        using var bitmap = Conversion.ToImage(pdfContent, pageNumber - 1);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, quality: 100);

        return await _ocrEngine.ExtractTextAsync(encoded.ToArray(), cancellationToken).ConfigureAwait(false);
    }
}
