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
    private readonly IOcrEngine _ocrEngine;
    private readonly ILogger<PdfDocumentParser> _logger;

    public PdfDocumentParser(IOcrEngine ocrEngine, ILogger<PdfDocumentParser> logger)
    {
        _ocrEngine = ocrEngine;
        _logger = logger;
    }

    public async Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        foreach (var section in await ExtractSectionsAsync(content, cancellationToken).ConfigureAwait(false))
        {
            text.AppendLine(section.Text);
        }

        return text.ToString();
    }

    /// <summary>Returns one section per page that has native or OCR text, numbered from 1.</summary>
    public async Task<IReadOnlyList<DocumentSection>> ExtractSectionsAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var sections = new List<DocumentSection>();

        using (var document = PdfDocument.Open(content))
        {
            foreach (var page in document.GetPages())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.IsNullOrWhiteSpace(page.Text))
                {
                    sections.Add(new DocumentSection(page.Text, page.Number));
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

                sections.Add(new DocumentSection(ocrResult.Text, page.Number, FromOcr: true));
            }
        }

        return sections;
    }

    private async Task<OcrResult> RunOcrOnPageAsync(byte[] pdfContent, int pageNumber, CancellationToken cancellationToken)
    {
        // PDFtoImage pages are 0-indexed; PdfPig page numbers are 1-indexed.
        SKBitmap bitmap;
        if (OperatingSystem.IsWindows())
        {
            bitmap = Conversion.ToImage(pdfContent, pageNumber - 1);
        }
        else if (OperatingSystem.IsLinux())
        {
            bitmap = Conversion.ToImage(pdfContent, pageNumber - 1);
        }
        else if (OperatingSystem.IsMacOS())
        {
            bitmap = Conversion.ToImage(pdfContent, pageNumber - 1);
        }
        else
        {
            throw new PlatformNotSupportedException(
                "PDF page rasterization for OCR is supported on Windows, Linux, and macOS.");
        }

        using (bitmap)
        {
            using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, quality: 100);
            return await _ocrEngine.ExtractTextAsync(encoded.ToArray(), cancellationToken).ConfigureAwait(false);
        }
    }
}
