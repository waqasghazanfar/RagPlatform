using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;

namespace LocalRag.Plugins.Rag;

/// <summary>
/// Semantic Kernel plugin for retrieval: embeds the query, searches the vector
/// store, and returns the retrieved passages (as prompt context) together with
/// the <see cref="Citation"/>s that back them.
/// </summary>
public sealed class RagPlugin
{
    private readonly IVectorStore _vectorStore;
    private readonly IEmbeddingGenerator<string, Embedding<float>> _embeddings;
    private readonly IQueryEmbeddingProvider? _queryEmbeddings;
    private readonly RagPluginOptions _options;

    public RagPlugin(
        IVectorStore vectorStore,
        IEmbeddingGenerator<string, Embedding<float>> embeddings,
        IOptions<RagPluginOptions> options,
        IQueryEmbeddingProvider? queryEmbeddings = null)
    {
        _vectorStore = vectorStore;
        _embeddings = embeddings;
        _queryEmbeddings = queryEmbeddings;
        _options = options.Value;
    }

    /// <summary>
    /// SK kernel function: searches the knowledge base and returns the retrieved
    /// passages formatted for prompt injection. Registered into the Kernel so it
    /// is available for (future) automatic function calling.
    /// </summary>
    [KernelFunction("SearchKnowledgeBase")]
    [Description("Searches the knowledge base for passages relevant to the query and returns them together with their source references.")]
    public async Task<string> SearchKnowledgeBaseAsync(string query)
    {
        var result = await SearchAsync(query).ConfigureAwait(false);
        return result.Context;
    }

    /// <summary>
    /// Embeds <paramref name="query"/>, retrieves up to top-K chunks that meet the
    /// score threshold, and returns both the prompt context and the deduplicated citations.
    /// </summary>
    public async Task<KnowledgeSearchResult> SearchAsync(
        string query,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return KnowledgeSearchResult.Empty;
        }

        var started = Stopwatch.GetTimestamp();
        using var activity = LocalRagTelemetry.ActivitySource.StartActivity("rag.search");
        try
        {
            var queryVector = await EmbedQueryAsync(query, cancellationToken).ConfigureAwait(false);

            var filter = _options.ScoreThreshold is { } threshold
                ? new VectorSearchFilter { ScoreThreshold = threshold }
                : null;
            var hits = await _vectorStore
                .SearchAsync(queryVector, _options.TopK, filter, cancellationToken)
                .ConfigureAwait(false);

            activity?.SetTag("rag.score_threshold", _options.ScoreThreshold);
            activity?.SetTag("rag.result_count", hits.Count);
            return new KnowledgeSearchResult(BuildContext(hits), BuildCitations(hits));
        }
        finally
        {
            LocalRagTelemetry.RecordRetrievalDuration(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private async Task<float[]> EmbedQueryAsync(string query, CancellationToken cancellationToken)
    {
        if (_queryEmbeddings is not null)
        {
            return await _queryEmbeddings.EmbedAsync(query, cancellationToken).ConfigureAwait(false);
        }

        var generated = await _embeddings
            .GenerateAsync(new[] { query }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return generated[0].Vector.ToArray();
    }

    /// <summary>
    /// Maps search hits to a deduplicated citation list. Multiple chunks from the
    /// same source collapse into a single citation; entries with no resolvable
    /// reference are dropped.
    /// </summary>
    public static IReadOnlyList<Citation> BuildCitations(IReadOnlyList<VectorSearchResult> hits) =>
        hits
            .Select(hit => BuildCitation(hit.Chunk))
            .Where(citation => !string.IsNullOrWhiteSpace(citation.Reference))
            .DistinctBy(citation => (citation.SourceType, citation.Reference))
            .ToList();

    /// <summary>
    /// Builds a single <see cref="Citation"/> from chunk metadata. A chunk's <see cref="ChunkMetadata.Url"/>
    /// (for example a file linked from a SQL record) is the reference users can open.
    /// </summary>
    public static Citation BuildCitation(ChunkMetadata chunk) => new()
    {
        SourceType = chunk.SourceType,
        Label = chunk.Label,
        Reference = chunk.Url ?? chunk.SourceKey,
    };

    private static string BuildContext(IReadOnlyList<VectorSearchResult> hits)
    {
        var builder = new StringBuilder();

        for (var i = 0; i < hits.Count; i++)
        {
            builder
                .Append('[').Append(i + 1).Append("] ")
                .Append(hits[i].Chunk.Label).Append(": ")
                .AppendLine(hits[i].Chunk.Text);
        }

        return builder.ToString();
    }
}
