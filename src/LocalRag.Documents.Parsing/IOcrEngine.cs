namespace LocalRag.Documents.Parsing;

public interface IOcrEngine
{
    Task<OcrResult> ExtractTextAsync(byte[] imageBytes, CancellationToken cancellationToken = default);
}
