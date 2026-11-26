namespace LocalRag.Plugins.Rag;

/// <summary>
/// Configuration for the RAG plugin. Bound from the <c>Rag</c> configuration
/// section; <see cref="TopK"/> controls how many chunks are retrieved per query
/// and <see cref="ScoreThreshold"/> drops chunks that are unrelated to it.
/// </summary>
public sealed class RagPluginOptions
{
    public const string SectionName = "Rag";

    /// <summary>The default <see cref="ScoreThreshold"/>, calibrated for <c>bge-m3</c> cosine similarity.</summary>
    public const float DefaultScoreThreshold = 0.45f;

    /// <summary>Maximum number of chunks to retrieve and pass to the model.</summary>
    public int TopK { get; init; } = 3;

    /// <summary>
    /// Chunks scoring below this similarity are neither passed to the model nor cited.
    /// The value depends on the embedding model and must be re-calibrated when it changes;
    /// <c>null</c> (an empty configuration value) disables the threshold.
    /// </summary>
    public float? ScoreThreshold { get; init; } = DefaultScoreThreshold;
}
