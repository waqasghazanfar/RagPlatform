using LocalRag.Shared;

namespace LocalRag.Orchestration;

/// <summary>
/// Orchestrates a chat turn: applies system instructions, invokes the kernel,
/// and returns the assistant's answer. Citations are added in Phase 3.
/// </summary>
public interface IChatOrchestrator
{
    Task<string> GetResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default);
}
