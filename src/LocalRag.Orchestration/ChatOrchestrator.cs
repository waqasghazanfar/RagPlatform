using LocalRag.Plugins.Rag;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;

namespace LocalRag.Orchestration;

/// <summary>
/// Default <see cref="IChatOrchestrator"/>. Retrieves knowledge-base passages for
/// the latest user question, injects them into the system prompt, invokes the
/// chat-completion service, and returns the answer with its citations.
/// </summary>
public sealed class ChatOrchestrator : IChatOrchestrator
{
    private readonly Kernel _kernel;
    private readonly ISystemInstructionProvider _systemInstructionProvider;
    private readonly RagPlugin _ragPlugin;
    private readonly SqlCitationCollector _sqlCitations;
    private readonly bool _enableFunctionCalling;

    public ChatOrchestrator(
        Kernel kernel,
        ISystemInstructionProvider systemInstructionProvider,
        RagPlugin ragPlugin,
        SqlCitationCollector sqlCitations,
        IOptions<LlmProviderOptions> llmOptions)
    {
        _kernel = kernel;
        _systemInstructionProvider = systemInstructionProvider;
        _ragPlugin = ragPlugin;
        _sqlCitations = sqlCitations;
        _enableFunctionCalling = llmOptions.Value.EnableFunctionCalling;
    }

    public async Task<ChatResponse> GetResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default)
    {
        var systemInstruction = await _systemInstructionProvider
            .GetCurrentAsync(cancellationToken)
            .ConfigureAwait(false);

        var userQuery = history.LastOrDefault(m => m.Role == ChatRole.User)?.Content ?? string.Empty;
        var search = await _ragPlugin.SearchAsync(userQuery, cancellationToken).ConfigureAwait(false);

        var chatService = _kernel.GetRequiredService<IChatCompletionService>();

        var chatHistory = new ChatHistory();
        chatHistory.AddSystemMessage(BuildSystemPrompt(systemInstruction.InstructionText, search.Context));

        foreach (var message in history)
        {
            chatHistory.AddMessage(ToAuthorRole(message.Role), message.Content);
        }

        if (_enableFunctionCalling)
        {
            // SK function calling (auto-invoke) routes structured lookups to the
            // SQL plugin (Phase 5). Requires a provider that supports native tool
            // calling (the Ollama connector does not yet - see Phase 9).
            var executionSettings = new PromptExecutionSettings
            {
                FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(),
            };

            var sqlCitations = _sqlCitations.Begin();
            try
            {
                var response = await chatService
                    .GetChatMessageContentAsync(chatHistory, executionSettings, _kernel, cancellationToken)
                    .ConfigureAwait(false);

                var citations = search.Citations.Concat(sqlCitations).ToList();
                return new ChatResponse(response.Content ?? string.Empty, citations);
            }
            finally
            {
                _sqlCitations.End();
            }
        }

        var plainResponse = await chatService
            .GetChatMessageContentAsync(chatHistory, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        return new ChatResponse(plainResponse.Content ?? string.Empty, search.Citations);
    }

    private static string BuildSystemPrompt(string instruction, string context)
    {
        if (string.IsNullOrWhiteSpace(context))
        {
            return instruction;
        }

        return instruction +
            "\n\nUse the following retrieved information to answer the user's question. " +
            "Only base your answer on the retrieved information and cite the source references:\n" +
            context;
    }

    private static AuthorRole ToAuthorRole(ChatRole role) => role switch
    {
        ChatRole.System => AuthorRole.System,
        ChatRole.Assistant => AuthorRole.Assistant,
        _ => AuthorRole.User,
    };
}
