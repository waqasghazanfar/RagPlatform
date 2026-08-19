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
