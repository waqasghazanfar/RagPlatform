using LocalRag.Shared;

namespace LocalRag.SyncState;

public sealed class ConversationMessage
{
    public Guid Id { get; set; }

    public Guid ConversationId { get; set; }

    public ChatRole Role { get; set; }

    public required string Content { get; set; }

    public required string CitationsJson { get; set; }

    public int? TokenCount { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public Conversation Conversation { get; set; } = null!;
}
