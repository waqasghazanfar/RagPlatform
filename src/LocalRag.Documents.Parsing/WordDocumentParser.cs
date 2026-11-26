using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace LocalRag.Documents.Parsing;

/// <summary>Extracts text from Word (.docx) documents using OpenXml.</summary>
public sealed class WordDocumentParser : IDocumentParser
{
    public Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(content);
        using var document = WordprocessingDocument.Open(stream, false);

        var body = document.MainDocumentPart?.Document?.Body;
        if (body is null)
        {
            return Task.FromResult(string.Empty);
        }

        var text = string.Join('\n', body.Descendants<Paragraph>().Select(p => p.InnerText));
        return Task.FromResult(text);
    }
}
