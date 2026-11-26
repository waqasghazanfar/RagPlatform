using System.Text;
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
