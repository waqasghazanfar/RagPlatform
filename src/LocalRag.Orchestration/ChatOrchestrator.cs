using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using LocalRag.Plugins.Rag;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using Microsoft.Extensions.Logging;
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
    private const int ContextWindowTokens = 8192;
    private const int ToolSchemaAllowanceTokens = 512;
    internal const int MaxRequiredToolRetries = 1;
    internal const string RequiredSqlToolReminder =
        "Order data must come from a SQL tool result. Call the appropriate SQL tool now for the order part of the user's question, then answer.";
    private readonly Kernel _kernel;
    private readonly ISystemInstructionProvider _systemInstructionProvider;
    private readonly RagPlugin _ragPlugin;
    private readonly SqlCitationCollector _sqlCitations;
    private readonly ISqlConnectionStringProvider _sqlConnectionStrings;
    private readonly LlmProviderOptions _llmOptions;
    private readonly ILogger<ChatOrchestrator> _logger;

    public ChatOrchestrator(
        Kernel kernel,
        ISystemInstructionProvider systemInstructionProvider,
        RagPlugin ragPlugin,
        SqlCitationCollector sqlCitations,
        ISqlConnectionStringProvider sqlConnectionStrings,
        IOptions<LlmProviderOptions> llmOptions,
        ILogger<ChatOrchestrator> logger)
    {
        _kernel = kernel;
        _systemInstructionProvider = systemInstructionProvider;
        _ragPlugin = ragPlugin;
        _sqlCitations = sqlCitations;
        _sqlConnectionStrings = sqlConnectionStrings;
        _llmOptions = llmOptions.Value;
        _logger = logger;
    }

    public async Task<ChatResponse> GetResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();
        IReadOnlyList<Citation> citations = Array.Empty<Citation>();
        await foreach (var update in StreamResponseAsync(history, cancellationToken).ConfigureAwait(false))
        {
            if (update.Text is not null)
            {
                text.Append(update.Text);
            }

            if (update.Citations is not null)
            {
                citations = update.Citations;
            }
        }

        return new ChatResponse(text.ToString(), citations);
    }

    public IAsyncEnumerable<ChatResponseUpdate> StreamResponseAsync(
        IReadOnlyList<ChatMessage> history,
        CancellationToken cancellationToken = default) =>
        StreamResponseCoreAsync(history, cancellationToken);

    private async IAsyncEnumerable<ChatResponseUpdate> StreamResponseCoreAsync(
        IReadOnlyList<ChatMessage> history,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        using var activity = LocalRagTelemetry.ActivitySource.StartActivity("chat.request");

        try
        {
            var systemInstruction = await _systemInstructionProvider
                .GetCurrentAsync(cancellationToken)
                .ConfigureAwait(false);

            var userQuery = history.LastOrDefault(message => message.Role == ChatRole.User)?.Content ?? string.Empty;
            var search = await _ragPlugin.SearchAsync(userQuery, cancellationToken).ConfigureAwait(false);

            var chatService = _kernel.GetRequiredService<IChatCompletionService>();
            var sqlFunctions = _llmOptions.EnableFunctionCalling &&
                !string.IsNullOrWhiteSpace(await _sqlConnectionStrings
                    .GetConnectionStringAsync(cancellationToken)
                    .ConfigureAwait(false))
                ? GetSqlFunctions(_kernel)
                : Array.Empty<KernelFunction>();
            var systemPrompt = BuildSystemPrompt(systemInstruction.InstructionText, search.Context, sqlFunctions.Count > 0);
            var chatHistory = BuildChatHistory(
                systemPrompt,
                history,
                _llmOptions.MaxOutputTokens ?? 1024,
                out var removedMessageCount);

            if (removedMessageCount > 0)
            {
                _logger.LogInformation(
                    "Trimmed {RemovedMessageCount} older chat messages to fit the estimated {PromptTokenBudget}-token prompt budget.",
                    removedMessageCount,
                    Math.Max(0, ContextWindowTokens - (_llmOptions.MaxOutputTokens ?? 1024) - ToolSchemaAllowanceTokens));
            }

            var executionSettings = BuildExecutionSettings(_llmOptions);
            IReadOnlyList<Citation> citations = search.Citations;
            var requireSqlTool = sqlFunctions.Count > 0 && ShouldRequireSqlTool(history);
            if (sqlFunctions.Count > 0)
            {
                executionSettings.FunctionChoiceBehavior = requireSqlTool
                    ? FunctionChoiceBehavior.Required(functions: sqlFunctions)
                    : FunctionChoiceBehavior.Auto(functions: sqlFunctions);
                citations = _sqlCitations.Begin();
            }

            try
            {
                for (var attempt = 0; ; attempt++)
                {
                    // Ollama and some other OpenAI-compatible servers ignore tool_choice, so a required
                    // SQL call is verified here: text is held back until a tool call is observed.
                    var pending = requireSqlTool ? new List<string>() : null;
                    var stream = chatService
                        .GetStreamingChatMessageContentsAsync(chatHistory, executionSettings, _kernel, cancellationToken)
                        .WithCancellation(cancellationToken)
                        .ConfigureAwait(false)
                        .GetAsyncEnumerator();
                    try
                    {
                        while (true)
                        {
                            if (sqlFunctions.Count > 0)
                            {
                                // This iterator resumes on its consumer's execution context after every yield,
                                // which drops the AsyncLocal citation scope; SK may invoke a SQL function inside
                                // the next MoveNextAsync, so the scope is re-attached first.
                                _sqlCitations.Attach(citations);
                            }

                            if (!await stream.MoveNextAsync())
                            {
                                break;
                            }

                            var update = stream.Current;
                            if (pending is not null && update.Items.OfType<StreamingFunctionCallUpdateContent>().Any())
                            {
                                foreach (var heldText in pending)
                                {
                                    yield return new ChatResponseUpdate(heldText, null);
                                }

                                pending = null;
                            }

                            if (string.IsNullOrEmpty(update.Content))
                            {
                                continue;
                            }

                            if (pending is not null)
                            {
                                pending.Add(update.Content);
                            }
                            else
                            {
                                yield return new ChatResponseUpdate(update.Content, null);
                            }
                        }
                    }
                    finally
                    {
                        await stream.DisposeAsync();
                    }

                    if (pending is null)
                    {
                        break;
                    }

                    if (attempt >= MaxRequiredToolRetries)
                    {
                        _logger.LogWarning(
                            "The chat model answered an order question without calling a SQL tool after {Attempts} attempts; returning its answer unverified.",
                            attempt + 1);
                        foreach (var heldText in pending)
                        {
                            yield return new ChatResponseUpdate(heldText, null);
                        }

                        break;
                    }

                    _logger.LogWarning(
                        "The chat model answered an order question without calling a SQL tool; discarding the draft and retrying with an explicit tool instruction.");
                    chatHistory.AddSystemMessage(RequiredSqlToolReminder);
                    var retrySettings = BuildExecutionSettings(_llmOptions);
                    retrySettings.Temperature = 0;
                    retrySettings.FunctionChoiceBehavior = executionSettings.FunctionChoiceBehavior;
                    executionSettings = retrySettings;
                }

                var finalCitations = sqlFunctions.Count > 0
                    ? search.Citations.Concat(citations).ToArray()
                    : search.Citations;
                yield return new ChatResponseUpdate(null, finalCitations);
            }
            finally
            {
                if (sqlFunctions.Count > 0)
                {
                    _sqlCitations.End();
                }
            }
        }
        finally
        {
            LocalRagTelemetry.RecordChatDuration(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    internal static ChatHistory BuildChatHistory(
        string systemPrompt,
        IReadOnlyList<ChatMessage> history,
        int maxOutputTokens,
        out int removedMessageCount,
        int contextWindowTokens = ContextWindowTokens,
        int toolSchemaAllowanceTokens = ToolSchemaAllowanceTokens)
    {
        var tokenBudget = Math.Max(0, contextWindowTokens - maxOutputTokens - toolSchemaAllowanceTokens);
        var included = new bool[history.Count];
        var usedTokens = EstimateMessageTokens(systemPrompt);
        var latestUserIndex = -1;

        for (var i = 0; i < history.Count; i++)
        {
            if (history[i].Role == ChatRole.System)
            {
                included[i] = true;
                usedTokens += EstimateMessageTokens(history[i].Content);
            }

            if (history[i].Role == ChatRole.User)
            {
                latestUserIndex = i;
            }
        }

        if (latestUserIndex >= 0 && !included[latestUserIndex])
        {
            included[latestUserIndex] = true;
            usedTokens += EstimateMessageTokens(history[latestUserIndex].Content);
        }

        for (var i = history.Count - 1; i >= 0; i--)
        {
            if (included[i])
            {
                continue;
            }

            var messageTokens = EstimateMessageTokens(history[i].Content);
            if (usedTokens + messageTokens > tokenBudget)
            {
                break;
            }

            included[i] = true;
            usedTokens += messageTokens;
        }

        removedMessageCount = included.Count(isIncluded => !isIncluded);
        var chatHistory = new ChatHistory();
        chatHistory.AddSystemMessage(systemPrompt);

        for (var i = 0; i < history.Count; i++)
        {
            if (included[i])
            {
                chatHistory.AddMessage(ToAuthorRole(history[i].Role), history[i].Content);
            }
        }

        return chatHistory;
    }

    private static int EstimateMessageTokens(string content) => ((content.Length + 3) / 4) + 4;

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

    internal static bool ShouldRequireSqlTool(IReadOnlyList<ChatMessage> history)
    {
        var userMessages = history
            .Where(message => message.Role == ChatRole.User)
            .Select(message => message.Content)
            .ToArray();
        if (userMessages.Length == 0)
        {
            return false;
        }

        var latestQuestion = userMessages[^1];
        if (IsOrderQuestion(latestQuestion))
        {
            return true;
        }

        return Regex.IsMatch(latestQuestion, @"\b(it|its|they|their|that|those)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
            userMessages.Take(userMessages.Length - 1).Any(IsOrderQuestion);
    }

    private static bool IsOrderQuestion(string question)
    {
        var normalizedQuestion = ArabicIndicDigitNormalizer.ToAscii(question);
        if (!Regex.IsMatch(normalizedQuestion, @"\borders?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
            !normalizedQuestion.Contains("طلب", StringComparison.Ordinal))
        {
            return false;
        }

        return Regex.IsMatch(normalizedQuestion, @"\b\d+\b", RegexOptions.CultureInvariant) ||
            new[] { "status", "customer", "date", "total", "amount", "search", "find", "list", "show", "how many",
                "حالة", "عميل", "تاريخ", "إجمالي", "اجمالي", "مبلغ", "ابحث", "اعرض", "قائمة" }
                .Any(term => normalizedQuestion.Contains(term, StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<KernelFunction> GetSqlFunctions(Kernel kernel)
    {
        var plugin = kernel.Plugins.FirstOrDefault(
            candidate => string.Equals(candidate.Name, SqlPlugin.PluginName, StringComparison.Ordinal));
        return plugin is null ? Array.Empty<KernelFunction>() : plugin.ToList();
    }

    internal static string BuildSystemPrompt(string instruction, string context, bool sqlToolsAvailable)
    {
        instruction += "\n\n" + AnswerLanguageInstruction;
        if (sqlToolsAvailable)
        {
            instruction +=
                "\n\nIf any part of a question contains an order id or asks about customer orders, order status, date, or total, call the appropriate SQL tool before answering that part. " +
                "This rule still applies when the same question also asks about documents: use SQL for order data and retrieved passages for document facts. " +
                "Do not infer missing order data or the meaning of an unmapped status code. Use SearchOrdersByCustomer for customer order searches.";
        }

        if (string.IsNullOrWhiteSpace(context))
        {
            // Without retrieved passages the model otherwise answers from general knowledge and invents sources.
            return instruction + "\n\n" + (sqlToolsAvailable ? NoContextWithSqlInstruction : NoContextInstruction);
        }

        return instruction +
            "\n\nUse the following retrieved information to answer the user's question. " +
            "Only base your answer on the retrieved information and cite the source references:\n" +
            context;
    }

    internal const string AnswerLanguageInstruction =
        "Answer in the language of the user's question. Keep quoted passages and source names in their original language.";

    internal const string NoContextInstruction =
        "No knowledge-base passages were retrieved for this question. Do not answer from general knowledge or invent sources. Say: " +
        "in the user's language, the equivalent of 'I could not find the answer in the available sources.'";

    internal const string NoContextWithSqlInstruction =
        "No knowledge-base passages were retrieved for this question. Do not answer from general knowledge or invent sources. " +
        "Answer only from SQL tool results, cite the available SQL source references, and if they do not answer the question say: " +
        "in the user's language, the equivalent of 'I could not find the answer in the available sources.'";

    private static AuthorRole ToAuthorRole(ChatRole role) => role switch
    {
        ChatRole.System => AuthorRole.System,
        ChatRole.Assistant => AuthorRole.Assistant,
        _ => AuthorRole.User,
    };
}
