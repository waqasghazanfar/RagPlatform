namespace LocalRag.Documents.Parsing;

/// <summary>
/// Extracts plain text from a raw document. Implementations are stateless and
/// handle a single content format (PDF, Word, or HTML).
/// </summary>
public interface IDocumentParser
{
    Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default);
}
