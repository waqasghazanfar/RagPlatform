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
    public async Task PdfDocumentParser_ExtractsText()
    {
        var parser = new PdfDocumentParser(TestOcrEngine.Instance, NullLogger<PdfDocumentParser>.Instance);
        var bytes = CreateMinimalPdf("Hello from PDF");

        var text = await parser.ExtractTextAsync(bytes);

        Assert.Contains("Hello from PDF", text);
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

    private static byte[] CreateMinimalPdf(string text)
    {
        var content = $"BT /F1 12 Tf 72 720 Td ({text}) Tj ET";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };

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
