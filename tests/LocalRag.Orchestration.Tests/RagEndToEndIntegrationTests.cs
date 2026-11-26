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
/// End-to-end RAG test: seeds a Qdrant collection with real Ollama embeddings,
/// then asks a question through <see cref="IChatOrchestrator"/> and verifies the
/// answer carries citations. Skipped (or failed with
/// <c>LOCALRAG_REQUIRE_INTEGRATION=1</c>) when Qdrant/Ollama/models are unavailable.
/// </summary>
public class RagEndToEndIntegrationTests
{
    private const string OllamaEndpoint = "http://localhost:11434";
    private const string EmbeddingModel = "bge-m3";

    private readonly ITestOutputHelper _output;

    public RagEndToEndIntegrationTests(ITestOutputHelper output) => _output = output;

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task Chat_ReturnsAnswerWithCitations_WhenKnowledgeBaseSeeded()
    {
        var chatModel = Environment.GetEnvironmentVariable("LOCALRAG_TEST_CHAT_MODEL") ?? "qwen3:8b";

        var qdrantAvailable = await IsTcpAvailableAsync(6334);
        var ollamaAvailable = await IsTcpAvailableAsync(11434);
        var chatModelAvailable = await IsOllamaModelAvailableAsync(chatModel);
        var embeddingModelAvailable = await IsOllamaModelAvailableAsync(EmbeddingModel);
        IntegrationGuard.Require(
            qdrantAvailable && ollamaAvailable && chatModelAvailable && embeddingModelAvailable,
            $"Qdrant available: {qdrantAvailable}; Ollama available: {ollamaAvailable}; chat model '{chatModel}' available: {chatModelAvailable}; embedding model '{EmbeddingModel}' available: {embeddingModelAvailable}.");

        using var provider = BuildProvider(chatModel);

        var vectorStore = provider.GetRequiredService<IVectorStore>();
        var embeddings = provider.GetRequiredService<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>>();
        var orchestrator = provider.GetRequiredService<IChatOrchestrator>();

        try
        {
            await vectorStore.EnsureCollectionAsync();

            var chunks = new[]
            {
                new ChunkMetadata
                {
                    ChunkId = "seed-1",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "acme_facts.txt",
                    Text = "The Acme Corporation was founded in 1999 by Jane Doe in Austin, Texas.",
                    Label = "acme_facts.txt",
                },
                new ChunkMetadata
                {
                    ChunkId = "seed-2",
                    SourceType = CitationSourceType.Document,
                    SourceKey = "acme_products.txt",
                    Text = "Acme's flagship product, the WidgetPro 3000, was released in 2024.",
                    Label = "acme_products.txt",
                },
            };

            var generated = await embeddings.GenerateAsync(chunks.Select(c => c.Text).ToList());
            var vectors = generated.Select(v => v.Vector.ToArray()).ToList();

            await vectorStore.UpsertAsync(chunks, vectors);

            var response = await orchestrator.GetResponseAsync(new[]
            {
                new ChatMessage { Role = ChatRole.User, Content = "When was the Acme Corporation founded?" },
            });

            _output.WriteLine($"Answer: {response.Text}");
            foreach (var citation in response.Citations)
            {
                _output.WriteLine($"  Citation: [{citation.SourceType}] {citation.Label} -> {citation.Reference}");
            }

            Assert.False(string.IsNullOrWhiteSpace(response.Text));
            Assert.NotEmpty(response.Citations);
            Assert.Contains("1999", response.Text);
        }
        finally
        {
            await vectorStore.DeleteCollectionAsync();
        }
    }

    private static ServiceProvider BuildProvider(string chatModel)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VectorStore:Host"] = "localhost",
                ["VectorStore:Port"] = "6334",
                ["VectorStore:CollectionName"] = $"rag_test_{Guid.NewGuid():N}",
                ["VectorStore:VectorSize"] = "1024",
                ["Llm:ProviderKind"] = "OpenAiCompatible",
                ["Llm:Endpoint"] = $"{OllamaEndpoint}/v1",
                ["Llm:ModelId"] = chatModel,
                ["Llm:EmbeddingModelId"] = EmbeddingModel,
                ["Llm:ReasoningEffort"] = "none",
                ["SystemInstruction:InstructionText"] = "You are a helpful assistant that answers using only the retrieved information and cites its sources.",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestVectorStore(configuration);
        services.AddOrchestration(configuration);

        return services.BuildServiceProvider();
    }

    private static async Task<bool> IsTcpAvailableAsync(int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync("127.0.0.1", port, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> IsOllamaModelAvailableAsync(string model)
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
