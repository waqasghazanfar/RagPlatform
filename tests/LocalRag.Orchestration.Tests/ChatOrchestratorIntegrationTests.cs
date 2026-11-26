using System.Net.Sockets;
using System.Text.Json;
using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace LocalRag.Orchestration.Tests;

/// <summary>
/// End-to-end test of <see cref="IChatOrchestrator"/> against a real Ollama
/// instance. Skipped when Ollama or the configured chat model is not available
/// (or failed with <c>LOCALRAG_REQUIRE_INTEGRATION=1</c>).
/// </summary>
public class ChatOrchestratorIntegrationTests
{
    private const string OllamaEndpoint = "http://localhost:11434";
    private const int OllamaPort = 11434;
    private const string DefaultModel = "qwen3:8b";

    private readonly ITestOutputHelper _output;

    public ChatOrchestratorIntegrationTests(ITestOutputHelper output) => _output = output;

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task GetResponseAsync_ReturnsNonEmptyAnswer_WhenOllamaAndModelAvailable()
    {
        var model = Environment.GetEnvironmentVariable("LOCALRAG_TEST_CHAT_MODEL") ?? DefaultModel;

        var ollamaAvailable = await IsOllamaAvailableAsync();
        var qdrantAvailable = await IsQdrantAvailableAsync();
        var modelAvailable = await IsModelAvailableAsync(model);
        IntegrationGuard.Require(
            ollamaAvailable && qdrantAvailable && modelAvailable,
            $"Ollama available: {ollamaAvailable}; Qdrant available: {qdrantAvailable}; model '{model}' available: {modelAvailable}.");

        using var provider = BuildServiceProvider(model);
        var vectorStore = provider.GetRequiredService<IVectorStore>();
        try
        {
            await vectorStore.EnsureCollectionAsync();
            var orchestrator = provider.GetRequiredService<IChatOrchestrator>();

            var response = await orchestrator.GetResponseAsync(new[]
            {
                new ChatMessage { Role = ChatRole.User, Content = "Reply with exactly the word: hello" },
            });

            _output.WriteLine($"Ollama answer: {response.Text}");
            _output.WriteLine($"Citations: {response.Citations.Count}");

            Assert.False(string.IsNullOrWhiteSpace(response.Text));
        }
        finally
        {
            await vectorStore.DeleteCollectionAsync();
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task StreamResponseAsync_EmitsTextAndFinalCitations_WhenOllamaAndModelAvailable()
    {
        var model = Environment.GetEnvironmentVariable("LOCALRAG_TEST_CHAT_MODEL") ?? DefaultModel;

        var ollamaAvailable = await IsOllamaAvailableAsync();
        var qdrantAvailable = await IsQdrantAvailableAsync();
        var modelAvailable = await IsModelAvailableAsync(model);
        IntegrationGuard.Require(
            ollamaAvailable && qdrantAvailable && modelAvailable,
            $"Ollama available: {ollamaAvailable}; Qdrant available: {qdrantAvailable}; model '{model}' available: {modelAvailable}.");

        using var provider = BuildServiceProvider(model);
        var vectorStore = provider.GetRequiredService<IVectorStore>();
        try
        {
            await vectorStore.EnsureCollectionAsync();
            var orchestrator = provider.GetRequiredService<IChatOrchestrator>();
            var text = new System.Text.StringBuilder();
            IReadOnlyList<Citation>? citations = null;

            await foreach (var update in orchestrator.StreamResponseAsync(new[]
            {
                new ChatMessage { Role = ChatRole.User, Content = "Reply with exactly the word: hello" },
            }))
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

            Assert.False(string.IsNullOrWhiteSpace(text.ToString()));
            Assert.NotNull(citations);
        }
        finally
        {
            await vectorStore.DeleteCollectionAsync();
        }
    }

    private static ServiceProvider BuildServiceProvider(string model)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VectorStore:Host"] = "localhost",
                ["VectorStore:Port"] = "6334",
                ["VectorStore:CollectionName"] = $"chat_test_{Guid.NewGuid():N}",
                ["VectorStore:VectorSize"] = "1024",
                ["Llm:ProviderKind"] = "OpenAiCompatible",
                ["Llm:Endpoint"] = $"{OllamaEndpoint}/v1",
                ["Llm:ModelId"] = model,
                ["Llm:EmbeddingModelId"] = "bge-m3",
                ["Llm:ReasoningEffort"] = "none",
                ["SystemInstruction:InstructionText"] = "You are a helpful assistant.",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestVectorStore(configuration);
        services.AddOrchestration(configuration);
        return services.BuildServiceProvider();
    }

    private static async Task<bool> IsOllamaAvailableAsync()
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync("127.0.0.1", OllamaPort, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> IsQdrantAvailableAsync()
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync("127.0.0.1", 6334, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> IsModelAvailableAsync(string model)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var json = await http.GetStringAsync($"{OllamaEndpoint}/api/tags");
            using var doc = JsonDocument.Parse(json);

            return doc.RootElement
                .GetProperty("models")
                .EnumerateArray()
                .Select(m => m.GetProperty("name").GetString())
                .Any(name => name == model || name == $"{model}:latest");
        }
        catch
        {
            return false;
        }
    }
}
