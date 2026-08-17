using System.Text;
using HtmlAgilityPack;

namespace LocalRag.Documents.Parsing;

/// <summary>Extracts text from HTML content using HtmlAgilityPack (used for URL ingestion).</summary>
public sealed class HtmlDocumentParser : IDocumentParser
{
    public Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var html = Encoding.UTF8.GetString(content);

        var document = new HtmlDocument();
        document.LoadHtml(html);

        return Task.FromResult(document.DocumentNode.InnerText);
    }
}
