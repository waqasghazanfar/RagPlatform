namespace LocalRag.Plugins.Rag;

/// <summary>
/// Configuration for the RAG plugin. Bound from the <c>Rag</c> configuration
/// section; <see cref="TopK"/> controls how many chunks are retrieved per query.
/// </summary>
public sealed class RagPluginOptions
{
    public const string SectionName = "Rag";

    /// <summary>Maximum number of chunks to retrieve and pass to the model.</summary>
    public int TopK { get; init; } = 3;
}
