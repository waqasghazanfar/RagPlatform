namespace LocalRag.Documents.Parsing;

/// <summary>
/// Extracts plain text from a raw document. Implementations are stateless and
/// handle a single content format (PDF, Word, or HTML).
/// </summary>
public interface IDocumentParser
{
    Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Extracts the document as sections (pages, sheets) so chunks and citations can carry a locator.
    /// Formats without a natural locator return the whole text as one section.
    /// </summary>
    async Task<IReadOnlyList<DocumentSection>> ExtractSectionsAsync(byte[] content, CancellationToken cancellationToken = default) =>
        [new DocumentSection(await ExtractTextAsync(content, cancellationToken).ConfigureAwait(false))];
}
