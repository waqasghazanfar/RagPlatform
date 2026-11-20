using LocalRag.Plugins.Rag;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using ChatReasoningEffortLevel = OpenAI.Chat.ChatReasoningEffortLevel;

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
    private readonly LlmProviderOptions _llmOptions;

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
        _llmOptions = llmOptions.Value;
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

        var executionSettings = BuildExecutionSettings(_llmOptions);
        if (_llmOptions.EnableFunctionCalling)
        {
            executionSettings.FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(
                functions: GetSqlFunctions(_kernel));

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
            .GetChatMessageContentAsync(chatHistory, executionSettings, _kernel, cancellationToken)
            .ConfigureAwait(false);

        return new ChatResponse(plainResponse.Content ?? string.Empty, search.Citations);
    }

    internal static OpenAIPromptExecutionSettings BuildExecutionSettings(LlmProviderOptions options)
    {
        var settings = new OpenAIPromptExecutionSettings
        {
            Temperature = options.Temperature,
            MaxTokens = options.MaxOutputTokens,
        };

        if (!string.IsNullOrWhiteSpace(options.ReasoningEffort))
        {
            // SK 1.82 requires the typed value; passing the string is rejected.
#pragma warning disable OPENAI001
            settings.ReasoningEffort = new ChatReasoningEffortLevel(options.ReasoningEffort);
#pragma warning restore OPENAI001
        }

        return settings;
    }

    internal static IReadOnlyList<KernelFunction> GetSqlFunctions(Kernel kernel) =>
        kernel.Plugins[SqlPlugin.PluginName].ToList();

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
