using LocalRag.Ingestion.Worker;
using Microsoft.Extensions.AI;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class OpenAiTextEmbedderTests
{
    [Fact]
    public async Task EmbedAsync_MapsGeneratedVectorsInInputOrder()
    {
        var generator = new FakeGenerator();
        var embedder = new OpenAiTextEmbedder(generator);

        var embeddings = await embedder.EmbedAsync(["first", "second"]);

        Assert.Equal(new[] { "first", "second" }, generator.Inputs);
        Assert.Equal(new[] { 1f, 2f }, embeddings[0]);
        Assert.Equal(new[] { 3f, 4f }, embeddings[1]);
    }

    [Fact]
    public async Task EmbedAsync_EmptyInput_DoesNotCallGenerator()
    {
        var generator = new FakeGenerator();
        var embedder = new OpenAiTextEmbedder(generator);

        Assert.Empty(await embedder.EmbedAsync([]));
        Assert.Empty(generator.Inputs);
    }

    [Fact]
    public async Task EmbedAsync_PropagatesCancellation()
    {
        var embedder = new OpenAiTextEmbedder(new FakeGenerator());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => embedder.EmbedAsync(["query"], cancellation.Token));
    }

    private sealed class FakeGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string> Inputs { get; } = [];

        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Inputs.AddRange(values);
            return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(
            [
                new Embedding<float>(new float[] { 1, 2 }),
                new Embedding<float>(new float[] { 3, 4 }),
            ]));
        }

        public object? GetService(Type serviceType, object? key = null) => null;
        public void Dispose() { }
    }
}
