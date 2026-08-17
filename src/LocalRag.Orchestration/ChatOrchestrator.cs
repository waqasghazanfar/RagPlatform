using LocalRag.Shared;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace LocalRag.Orchestration;

/// <summary>
/// Default <see cref="IChatOrchestrator"/>. Injects the current system instruction,
/// forwards the conversation history to the chat-completion service, and returns
/// the assistant's response text.
/// </summary>
public sealed class ChatOrchestrator : IChatOrchestrator
{
    private readonly Kernel _kernel;
    private readonly ISystemInstructionProvider _systemInstructionProvider;

    public ChatOrchestrator(Kernel kernel, ISystemInstructionProvider systemInstructionProvider)
    {
        _kernel = kernel;
        _systemInstructionProvider = systemInstructionProvider;
    }

    public async Task<string> GetResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default)
    {
        var systemInstruction = await _systemInstructionProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var chatService = _kernel.GetRequiredService<IChatCompletionService>();

        var chatHistory = new ChatHistory();
        chatHistory.AddSystemMessage(systemInstruction.InstructionText);

        foreach (var message in history)
        {
            chatHistory.AddMessage(ToAuthorRole(message.Role), message.Content);
        }

        var response = await chatService
            .GetChatMessageContentAsync(chatHistory, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return response.Content ?? string.Empty;
    }

    private static AuthorRole ToAuthorRole(ChatRole role) => role switch
    {
        ChatRole.System => AuthorRole.System,
        ChatRole.Assistant => AuthorRole.Assistant,
        _ => AuthorRole.User,
    };
}
