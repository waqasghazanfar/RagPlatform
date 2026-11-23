using Microsoft.Extensions.AI;

namespace LocalRag.Ingestion.Worker;

/// <summary>Adapts the configured OpenAI-compatible generator to the ingestion contract.</summary>
public sealed class OpenAiTextEmbedder(IEmbeddingGenerator<string, Embedding<float>> generator) : ITextEmbedder
{
    public async Task<IReadOnlyList<float[]>> EmbedAsync(
        IReadOnlyList<string> texts,
        CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0)
        {
            return Array.Empty<float[]>();
        }

        var generated = await generator.GenerateAsync(texts, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (generated.Count != texts.Count)
        {
            throw new InvalidOperationException(
                $"Embedding service returned {generated.Count} vectors for {texts.Count} inputs.");
        }

        return generated.Select(embedding => embedding.Vector.ToArray()).ToArray();
    }
}
