namespace LocalRag.Shared;

/// <summary>
/// Role of the participant that authored a <see cref="ChatMessage"/>.
/// </summary>
public enum ChatRole
{
    System,
    User,
    Assistant
}

/// <summary>
/// A single message exchanged between the user, the assistant, and the system,
/// used to carry conversation history between the UI and the orchestration layer.
/// </summary>
public sealed class ChatMessage
{
    public required ChatRole Role { get; init; }

    public required string Content { get; init; }

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}
