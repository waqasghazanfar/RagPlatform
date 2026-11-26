using System.Runtime.CompilerServices;
using LocalRag.Data.VectorStore;
using LocalRag.Plugins.Rag;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;
using ChatMessage = LocalRag.Shared.ChatMessage;
using ChatRole = LocalRag.Shared.ChatRole;

namespace LocalRag.Orchestration.Tests;

/// <summary>
/// Ollama ignores <c>tool_choice</c>, so the orchestrator itself verifies that a
/// SQL-required turn actually produced a tool call.
/// </summary>
public sealed class RequiredSqlToolTests
{
    private static readonly ChatMessage[] OrderQuestion =
    [
        new() { Role = ChatRole.User, Content = "What is the total amount for order 123?" },
    ];

    [Fact]
    public async Task RequiredTurn_DiscardsDraftWithoutToolCall_AndRetriesWithReminder()
    {
        var chat = new ScriptedChatService(
            [Text("The total is not available.")],
            [ToolCall(), Text("The total is 1234.56.")]);

        var response = await CreateOrchestrator(chat).GetResponseAsync(OrderQuestion);

        Assert.Equal("The total is 1234.56.", response.Text);
        Assert.Equal(2, chat.Calls.Count);
        Assert.Equal(ChatOrchestrator.RequiredSqlToolReminder, chat.Calls[1].LastMessage);
        Assert.Equal(0d, chat.Calls[1].Temperature);
    }

    [Fact]
    public async Task RequiredTurn_StreamsAnswerWithoutRetry_WhenToolIsCalled()
    {
        var chat = new ScriptedChatService([Text("Checking. "), ToolCall(), Text("Shipped.")]);

        var response = await CreateOrchestrator(chat).GetResponseAsync(OrderQuestion);

        Assert.Equal("Checking. Shipped.", response.Text);
        Assert.Single(chat.Calls);
    }

    [Fact]
    public async Task RequiredTurn_KeepsSqlCitation_WhenTextIsStreamedBeforeTheToolRuns()
    {
        var citations = new SqlCitationCollector();
        var chat = new ScriptedChatService([Text("Checking. "), ToolCall(), Text("Shipped.")])
        {
            // SK invokes the function in the MoveNextAsync that follows the tool-call chunk,
            // after this orchestrator has already yielded the held text to its consumer.
            OnToolInvoked = () => citations.Add(new Citation { SourceType = CitationSourceType.SqlRow, Label = "Order #123", Reference = "123" }),
        };

        var response = await CreateOrchestrator(chat, citations: citations).GetResponseAsync(OrderQuestion);

        Assert.Contains(response.Citations, citation => citation.SourceType == CitationSourceType.SqlRow && citation.Reference == "123");
    }

    [Fact]
    public async Task RequiredTurn_ReturnsRetryAnswer_WhenRetryAlsoSkipsTool()
    {
        var chat = new ScriptedChatService(
            [Text("First draft.")],
            [Text("Second draft.")],
            [Text("Unexpected third call.")]);

        var response = await CreateOrchestrator(chat).GetResponseAsync(OrderQuestion);

        Assert.Equal("Second draft.", response.Text);
        Assert.Equal(1 + ChatOrchestrator.MaxRequiredToolRetries, chat.Calls.Count);
    }

    [Fact]
    public async Task OptionalTurn_StreamsWithoutToolCall_AndDoesNotRetry()
    {
        var chat = new ScriptedChatService([Text("Founded in 1999.")]);

        var response = await CreateOrchestrator(chat).GetResponseAsync(
        [
            new ChatMessage { Role = ChatRole.User, Content = "When was Acme founded?" },
        ]);

        Assert.Equal("Founded in 1999.", response.Text);
        Assert.Single(chat.Calls);
        Assert.True(chat.Calls[0].ToolsOffered);
    }

    [Fact]
    public async Task OrderQuestion_OffersNoSqlTools_WhenNoConnectionStringIsAvailable()
    {
        var chat = new ScriptedChatService([Text("I don't know.")]);

        var response = await CreateOrchestrator(chat, connectionString: null).GetResponseAsync(OrderQuestion);

        Assert.Equal("I don't know.", response.Text);
        var call = Assert.Single(chat.Calls);
        Assert.False(call.ToolsOffered);
    }

    private static ChatOrchestrator CreateOrchestrator(
        ScriptedChatService chat,
        string? connectionString = "Server=test;Database=Test",
        SqlCitationCollector? citations = null)
    {
        var builder = Kernel.CreateBuilder();
        builder.Services.AddSingleton<IChatCompletionService>(chat);
        var kernel = builder.Build();
        kernel.Plugins.AddFromFunctions(
            SqlPlugin.PluginName,
            [KernelFunctionFactory.CreateFromMethod((int orderId) => $"Order {orderId}", "GetOrderById")]);

        var ragPlugin = new RagPlugin(
            new EmptyVectorStore(),
            new UnusedEmbeddingGenerator(),
            Options.Create(new RagPluginOptions()),
            new FixedQueryEmbeddings());

        return new ChatOrchestrator(
            kernel,
            new FixedInstructionProvider(),
            ragPlugin,
            citations ?? new SqlCitationCollector(),
            new FixedConnectionStrings(connectionString),
            Options.Create(new LlmProviderOptions
            {
                Endpoint = "http://localhost:11434/v1",
                ModelId = "test-model",
                EnableFunctionCalling = true,
            }),
            NullLogger<ChatOrchestrator>.Instance);
    }

    private static StreamingChatMessageContent Text(string text) => new(AuthorRole.Assistant, text);

    private static StreamingChatMessageContent ToolCall()
    {
        var update = new StreamingChatMessageContent(AuthorRole.Assistant, content: null);
        update.Items.Add(new StreamingFunctionCallUpdateContent(
            callId: "call-1",
            name: "Sql-GetOrderById",
            arguments: "{\"orderId\":123}",
            functionCallIndex: 0));
        return update;
    }

    private sealed record ChatCall(string? LastMessage, double? Temperature, bool ToolsOffered);

    private sealed class ScriptedChatService(params StreamingChatMessageContent[][] responses) : IChatCompletionService
    {
        public List<ChatCall> Calls { get; } = [];

        public Action? OnToolInvoked { get; init; }

        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(
            ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var temperature = (executionSettings as Microsoft.SemanticKernel.Connectors.OpenAI.OpenAIPromptExecutionSettings)?.Temperature;
            Calls.Add(new ChatCall(chatHistory[^1].Content, temperature, executionSettings?.FunctionChoiceBehavior is not null));
            foreach (var update in responses[Calls.Count - 1])
            {
                await Task.Yield();
                yield return update;
                if (update.Items.OfType<StreamingFunctionCallUpdateContent>().Any())
                {
                    OnToolInvoked?.Invoke();
                }
            }
        }
    }

    private sealed class FixedInstructionProvider : ISystemInstructionProvider
    {
        public Task<SystemInstructionSettings> GetCurrentAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemInstructionSettings { InstructionText = "Be concise." });
    }

    private sealed class FixedConnectionStrings(string? connectionString) : ISqlConnectionStringProvider
    {
        public Task<string?> GetConnectionStringAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(connectionString);
    }

    private sealed class FixedQueryEmbeddings : IQueryEmbeddingProvider
    {
        public Task<float[]> EmbedAsync(string query, CancellationToken cancellationToken = default) =>
            Task.FromResult(new[] { 1f });
    }

    private sealed class UnusedEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
    {
        public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
            IEnumerable<string> values,
            EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private sealed class EmptyVectorStore : IVectorStore
    {
        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task UpsertAsync(
            IReadOnlyList<ChunkMetadata> chunks,
            IReadOnlyList<float[]> vectors,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteBySourceAsync(
            string sourceKey,
            string? exceptVersion = null,
            CancellationToken cancellationToken = default,
            string? sourceScope = null,
            string? partKey = null,
            string? exceptReplacementToken = null) => Task.CompletedTask;

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            VectorSearchFilter? filter = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>([]);

        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
