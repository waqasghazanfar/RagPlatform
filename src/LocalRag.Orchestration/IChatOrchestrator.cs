using LocalRag.Shared;

namespace LocalRag.Orchestration;

/// <summary>
/// Orchestrates a chat turn: applies system instructions, retrieves relevant
/// knowledge-base passages, invokes the kernel, and returns the answer together
/// with its citations.
/// </summary>
public interface IChatOrchestrator
{
    Task<ChatResponse> GetResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<ChatResponseUpdate> StreamResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default);
}
