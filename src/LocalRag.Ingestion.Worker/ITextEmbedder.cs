namespace LocalRag.Ingestion.Worker;

/// <summary>Generates embedding vectors for text (lightweight, no Semantic Kernel dependency).</summary>
public interface ITextEmbedder
{
    Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default);
}
