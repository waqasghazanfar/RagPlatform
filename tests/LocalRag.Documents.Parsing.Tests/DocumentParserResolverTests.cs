using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using LocalRag.Shared;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class DocumentParserResolverTests
{
    [Theory]
    [InlineData(IngestionContentKind.PdfBlob)]
    [InlineData(IngestionContentKind.WordBlob)]
    [InlineData(IngestionContentKind.Url)]
    [InlineData(IngestionContentKind.Excel)]
    [InlineData(IngestionContentKind.Csv)]
    [InlineData(IngestionContentKind.Image)]
    [InlineData(IngestionContentKind.Text)]
    public void GetParser_ResolvesEveryContentKind(IngestionContentKind kind)
    {
        var resolver = CreateResolver();

        var parser = resolver.GetParser(kind);

        Assert.NotNull(parser);
    }

    [Fact]
    public void GetParser_Throws_ForUnregisteredKind()
    {
        var resolver = CreateResolver();

        var exception = Assert.Throws<NotSupportedException>(() => resolver.GetParser((IngestionContentKind)999));

        Assert.Contains("No document parser is registered", exception.Message);
    }

    [Fact]
    public void GetParser_WithContent_ReroutesPdfInExcelMapping()
    {
        var parser = CreateResolver().GetParser(IngestionContentKind.Excel, Encoding.ASCII.GetBytes("%PDF-1.7"));

        Assert.IsType<PdfDocumentParser>(parser);
    }

    [Fact]
    public void GetParser_WithContent_ReroutesDocxInPdfMapping()
    {
        var docx = DocumentFormatDetectorTests.CreateZip("word/document.xml");

        var parser = CreateResolver().GetParser(IngestionContentKind.PdfBlob, docx);

        Assert.IsType<WordDocumentParser>(parser);
    }

    [Fact]
    public void GetParser_WithContent_KeepsCsvParserForText()
    {
        var parser = CreateResolver().GetParser(IngestionContentKind.Csv, Encoding.UTF8.GetBytes("a,b\n1,2"));

        Assert.IsType<CsvDocumentParser>(parser);
    }

    [Fact]
    public void GetParser_WithContent_KeepsHtmlParserForUrlText()
    {
        var parser = CreateResolver().GetParser(IngestionContentKind.Url, Encoding.UTF8.GetBytes("plain body"));

        Assert.IsType<HtmlDocumentParser>(parser);
    }

    [Fact]
    public void GetParser_WithContent_RoutesPdfDownloadedFromUrl()
    {
        var parser = CreateResolver().GetParser(IngestionContentKind.Url, Encoding.ASCII.GetBytes("%PDF-1.4"));

        Assert.IsType<PdfDocumentParser>(parser);
    }

    [Fact]
    public void GetParser_WithContent_RoutesImageInPdfMapping()
    {
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 };

        var parser = CreateResolver().GetParser(IngestionContentKind.PdfBlob, png);

        Assert.IsType<ImageDocumentParser>(parser);
    }

    [Fact]
    public void GetParser_WithContent_ThrowsForLegacyOle2()
    {
        var ole2 = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00 };

        var exception = Assert.Throws<UnsupportedDocumentFormatException>(
            () => CreateResolver().GetParser(IngestionContentKind.WordBlob, ole2));

        Assert.Equal(DocumentFormat.Ole2, exception.DetectedFormat);
    }

    [Fact]
    public void GetParser_WithContent_ThrowsForTextInPdfMapping()
    {
        Assert.Throws<UnsupportedDocumentFormatException>(
            () => CreateResolver().GetParser(IngestionContentKind.PdfBlob, Encoding.UTF8.GetBytes("not a pdf")));
    }

    [Fact]
    public void GetParser_WithContent_ThrowsForBinaryGarbage()
    {
        Assert.Throws<UnsupportedDocumentFormatException>(
            () => CreateResolver().GetParser(IngestionContentKind.Excel, [0x00, 0x01, 0xFE, 0xFF]));
    }

    [Fact]
    public async Task ExtractTextAsync_ReturnsTextForReadableDocument()
    {
        var text = await CreateResolver().ExtractTextAsync(
            IngestionContentKind.Csv,
            Encoding.UTF8.GetBytes("name,city\nJane,Austin"));

        Assert.Contains("Austin", text);
    }

    [Fact]
    public async Task ExtractTextAsync_ThrowsNoExtractableText_WhenDocumentHasNoText()
    {
        var exception = await Assert.ThrowsAsync<DocumentExtractionException>(
            () => CreateResolver().ExtractTextAsync(IngestionContentKind.WordBlob, CreateDocx(" \t ")));

        Assert.Equal(ExtractionFailureReason.NoExtractableText, exception.Reason);
        Assert.Equal(DocumentFormat.Docx, exception.DetectedFormat);
        Assert.StartsWith("NoExtractableText:", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExtractTextAsync_ThrowsCorrupt_ForMalformedPdf()
    {
        var exception = await Assert.ThrowsAsync<DocumentExtractionException>(
            () => CreateResolver().ExtractTextAsync(IngestionContentKind.PdfBlob, Encoding.ASCII.GetBytes("%PDF-1.7 corrupt body")));

        Assert.Equal(ExtractionFailureReason.Corrupt, exception.Reason);
        Assert.NotNull(exception.InnerException);
    }

    [Fact]
    public async Task ExtractTextAsync_ThrowsEncrypted_ForPasswordProtectedOfficeDocument()
    {
        byte[] encrypted =
        [
            0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x00,
            .. Encoding.Unicode.GetBytes("EncryptionInfo"),
            .. Encoding.Unicode.GetBytes("EncryptedPackage"),
        ];

        var exception = await Assert.ThrowsAsync<DocumentExtractionException>(
            () => CreateResolver().ExtractTextAsync(IngestionContentKind.WordBlob, encrypted));

        Assert.Equal(ExtractionFailureReason.Encrypted, exception.Reason);
        Assert.Equal(DocumentFormat.Ole2, exception.DetectedFormat);
    }

    [Fact]
    public async Task ExtractTextAsync_ThrowsUnsupported_ForLegacyOle2WithoutEncryption()
    {
        var ole2 = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00 };

        await Assert.ThrowsAsync<UnsupportedDocumentFormatException>(
            () => CreateResolver().ExtractTextAsync(IngestionContentKind.WordBlob, ole2));
    }

    private static byte[] CreateDocx(string text)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var mainPart = document.AddMainDocumentPart();
            mainPart.Document = new Document(new Body(new Paragraph(new Run(new Text(text)))));
        }

        return stream.ToArray();
    }

    private static DocumentParserResolver CreateResolver()
    {
        return new DocumentParserResolver(
            new PdfDocumentParser(TestOcrEngine.Instance, NullLogger<PdfDocumentParser>.Instance),
            new WordDocumentParser(),
            new HtmlDocumentParser(),
            new ExcelDocumentParser(),
            new CsvDocumentParser(),
            new ImageDocumentParser(TestOcrEngine.Instance));
    }
}
