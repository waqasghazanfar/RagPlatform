using LocalRag.Shared;

namespace LocalRag.SyncState;

public interface IConversationStore
{
    Task<Guid> CreateAsync(string userId, string title, CancellationToken cancellationToken = default);

    Task<ConversationSnapshot?> GetAsync(Guid conversationId, string userId, CancellationToken cancellationToken = default);

    Task AppendMessageAsync(
        Guid conversationId,
        string userId,
        ChatRole role,
        string content,
        IReadOnlyList<Citation>? citations = null,
        int? tokenCount = null,
        CancellationToken cancellationToken = default);

    Task<int> DeleteExpiredAsync(DateTimeOffset olderThanUtc, CancellationToken cancellationToken = default);
}

public sealed record ConversationMessageSnapshot(
    ChatRole Role,
    string Content,
    IReadOnlyList<Citation> Citations,
    DateTimeOffset CreatedUtc,
    int? TokenCount);

public sealed record ConversationSnapshot(
    Guid Id,
    string Title,
    DateTimeOffset CreatedUtc,
    DateTimeOffset UpdatedUtc,
    IReadOnlyList<ConversationMessageSnapshot> Messages);
