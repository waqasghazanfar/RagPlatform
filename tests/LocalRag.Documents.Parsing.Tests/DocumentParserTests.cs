using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using LocalRag.Documents.Parsing;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class DocumentParserTests
{
    [Fact]
    public async Task HtmlDocumentParser_ExtractsText()
    {
        var parser = new HtmlDocumentParser();
        var html = "<html><body><h1>Title</h1><p>Hello <b>World</b></p></body></html>";

        var text = await parser.ExtractTextAsync(Encoding.UTF8.GetBytes(html));

        Assert.Contains("Title", text);
        Assert.Contains("Hello", text);
        Assert.Contains("World", text);
    }

    [Fact]
    public async Task WordDocumentParser_ExtractsText()
    {
        var parser = new WordDocumentParser();
        var bytes = CreateDocx("Hello from Word");

        var text = await parser.ExtractTextAsync(bytes);

        Assert.Contains("Hello from Word", text);
    }

    [Fact]
    public async Task HtmlDocumentParser_DropsScriptsAndCommentsAndSeparatesBlocks()
    {
        var parser = new HtmlDocumentParser();
        const string html = "<html><head><style>p{color:red}</style><script>var secret = 1;</script></head><body>" +
            "<h1>Title</h1><table><tr><td>Name</td><td>Age</td></tr><tr><td>Alice</td><td>30</td></tr></table>" +
            "<p>Hello <b>Wor</b>ld &amp; more</p><!-- hidden note --></body></html>";

        var text = await parser.ExtractTextAsync(Encoding.UTF8.GetBytes(html));

        Assert.DoesNotContain("secret", text);
        Assert.DoesNotContain("color", text);
        Assert.DoesNotContain("hidden", text);
        Assert.Equal(new[] { "Title", "Name Age", "Alice 30", "Hello World & more" }, text.Split('\n'));
    }

    [Fact]
    public async Task HtmlDocumentParser_SeparatesAdjacentXmlValues()
    {
        var parser = new HtmlDocumentParser();
        const string xml = "<?xml-stylesheet href=\"ProductDescription.xsl\" type=\"text/xsl\"?><p1:ProductDescription xmlns:p1=\"urn:x\" ProductModelName=\"Mountain 100\"><p1:Summary>" +
            "<html:p xmlns:html=\"urn:h\">Our top-of-the-line bike.</html:p></p1:Summary>" +
            "<Manufacturer><Name>AdventureWorks</Name><Copyright>2002</Copyright></Manufacturer></p1:ProductDescription>";

        var text = await parser.ExtractTextAsync(Encoding.UTF8.GetBytes(xml));

        Assert.Contains("Mountain 100", text);
        Assert.Contains("Our top-of-the-line bike.", text);
        Assert.Contains("AdventureWorks 2002", text);
        Assert.DoesNotContain("urn:", text);
        Assert.DoesNotContain("xsl", text);
    }

    [Fact]
    public async Task HtmlDocumentParser_IgnoresHtmlAttributes()
    {
        var text = await new HtmlDocumentParser().ExtractTextAsync(
            Encoding.UTF8.GetBytes("<p class=\"lead\"><a href=\"https://example.test/x\">Read more</a></p>"));

        Assert.Equal("Read more", text);
    }

    [Fact]
    public async Task PdfDocumentParser_ExtractsText()
    {
        var parser = new PdfDocumentParser(TestOcrEngine.Instance, NullLogger<PdfDocumentParser>.Instance);
        var bytes = CreateMinimalPdf("Hello from PDF");

        var text = await parser.ExtractTextAsync(bytes);

        Assert.Contains("Hello from PDF", text);
    }

    [Fact]
    public async Task PdfDocumentParser_ReturnsOneNumberedSectionPerPageWithText()
    {
        var parser = new PdfDocumentParser(TestOcrEngine.Instance, NullLogger<PdfDocumentParser>.Instance);
        var bytes = CreatePdf("First page text", "", "Third page text");

        var sections = await parser.ExtractSectionsAsync(bytes);

        Assert.Collection(
            sections,
            first => Assert.Equal((1, "First page text", false), (first.PageNumber!.Value, first.Text.Trim(), first.FromOcr)),
            third => Assert.Equal((3, "Third page text", false), (third.PageNumber!.Value, third.Text.Trim(), third.FromOcr)));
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

    private static byte[] CreateMinimalPdf(string text) => CreatePdf(text);

    private static byte[] CreatePdf(params string[] pageTexts)
    {
        var pageObjectIds = pageTexts.Select((_, index) => 4 + (index * 2)).ToArray();
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(' ', pageObjectIds.Select(id => $"{id} 0 R"))}] /Count {pageTexts.Length} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        for (var i = 0; i < pageTexts.Length; i++)
        {
            var content = pageTexts[i].Length == 0 ? "" : $"BT /F1 12 Tf 72 720 Td ({pageTexts[i]}) Tj ET";
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents {pageObjectIds[i] + 1} 0 R /Resources << /Font << /F1 3 0 R >> >> >>");
            objects.Add($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }

        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(sb.Length);
            sb.Append(i + 1).Append(" 0 obj\n");
            sb.Append(objects[i]);
            sb.Append("\nendobj\n");
        }

        var xrefOffset = sb.Length;
        sb.Append("xref\n0 ").Append(objects.Count + 1).Append('\n');
        sb.Append("0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            sb.Append(offset.ToString("D10")).Append(" 00000 n \n");
        }

        sb.Append("trailer\n<< /Size ").Append(objects.Count + 1).Append(" /Root 1 0 R >>\n");
        sb.Append("startxref\n").Append(xrefOffset).Append("\n%%EOF\n");

        return Encoding.ASCII.GetBytes(sb.ToString());
    }
}
