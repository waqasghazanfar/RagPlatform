using System.Text;
using UglyToad.PdfPig;

namespace LocalRag.Documents.Parsing;

/// <summary>Extracts text from PDF documents using PdfPig.</summary>
public sealed class PdfDocumentParser : IDocumentParser
{
    public Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();

        using var document = PdfDocument.Open(content);
        foreach (var page in document.GetPages())
        {
            text.AppendLine(page.Text);
        }

        return Task.FromResult(text.ToString());
    }
}
