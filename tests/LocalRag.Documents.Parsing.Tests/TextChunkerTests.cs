using LocalRag.Documents.Parsing;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class TextChunkerTests
{
    [Fact]
    public void Chunk_ReturnsSingleChunk_WhenTextShorterThanChunkSize()
    {
        var chunker = new TextChunker(chunkSize: 10, overlap: 2);

        var result = chunker.Chunk("one two three");

        var chunk = Assert.Single(result);
        Assert.Equal("one two three", chunk);
    }

    [Fact]
    public void Chunk_SplitsIntoMultipleChunks_WithoutOverlap()
    {
        var chunker = new TextChunker(chunkSize: 3, overlap: 0);
        var text = string.Join(' ', Enumerable.Range(1, 10).Select(i => $"w{i}"));

        var result = chunker.Chunk(text);

        Assert.Equal(4, result.Count); // 3 + 3 + 3 + 1 words
        Assert.Equal("w1 w2 w3", result[0]);
        Assert.Equal("w10", result[^1]);
    }

    [Fact]
    public void Chunk_AppliesOverlap()
    {
        var chunker = new TextChunker(chunkSize: 4, overlap: 2);
        var text = string.Join(' ', Enumerable.Range(1, 8).Select(i => $"w{i}"));

        var result = chunker.Chunk(text);

        Assert.Equal(3, result.Count);
        Assert.StartsWith("w1 ", result[0]);
        Assert.StartsWith("w3 ", result[1]); // overlap w3, w4
        Assert.StartsWith("w5 ", result[2]); // overlap w5, w6
    }

    [Fact]
    public void Chunk_ReturnsEmpty_ForBlankText()
    {
        var chunker = new TextChunker();

        Assert.Empty(chunker.Chunk(""));
        Assert.Empty(chunker.Chunk("   "));
        Assert.Empty(chunker.Chunk(null!));
    }

    [Fact]
    public void Constructor_Throws_ForInvalidArguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextChunker(chunkSize: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextChunker(chunkSize: 5, overlap: 5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new TextChunker(chunkSize: 5, overlap: -1));
    }
}
