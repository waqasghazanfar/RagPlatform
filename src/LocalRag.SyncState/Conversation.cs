namespace LocalRag.SyncState;

public sealed class Conversation
{
    public Guid Id { get; set; }

    public required string UserId { get; set; }

    public required string Title { get; set; }

    public DateTimeOffset CreatedUtc { get; set; }

    public DateTimeOffset UpdatedUtc { get; set; }

    public ICollection<ConversationMessage> Messages { get; } = new List<ConversationMessage>();
}
