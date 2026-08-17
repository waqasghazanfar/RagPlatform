namespace LocalRag.Documents.Parsing;

/// <summary>
/// Token-aware text chunker. Splits text on whitespace (approximating tokens as
/// words) and produces overlapping chunks of a configurable size.
/// </summary>
public sealed class TextChunker
{
    private readonly int _chunkSize;
    private readonly int _overlap;

    public TextChunker(int chunkSize = 500, int overlap = 50)
    {
        if (chunkSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize), "Chunk size must be greater than zero.");
        }

        if (overlap < 0 || overlap >= chunkSize)
        {
            throw new ArgumentOutOfRangeException(nameof(overlap), "Overlap must be non-negative and less than the chunk size.");
        }

        _chunkSize = chunkSize;
        _overlap = overlap;
    }

    /// <summary>
    /// Splits <paramref name="text"/> into overlapping chunks of at most
    /// <c>chunkSize</c> whitespace-delimited words.
    /// </summary>
    public IReadOnlyList<string> Chunk(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return Array.Empty<string>();
        }

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return Array.Empty<string>();
        }

        var chunks = new List<string>();
        var start = 0;
        while (start < words.Length)
        {
            var end = Math.Min(start + _chunkSize, words.Length);
            chunks.Add(string.Join(' ', words[start..end]));

            if (end >= words.Length)
            {
                break;
            }

            // Advance with overlap, guaranteeing forward progress.
            start = Math.Max(start + 1, end - _overlap);
        }

        return chunks;
    }
}
