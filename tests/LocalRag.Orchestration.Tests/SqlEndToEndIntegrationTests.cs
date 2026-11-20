using System.Net.Sockets;
using System.Text.Json;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace LocalRag.Orchestration.Tests;

/// <summary>
/// End-to-end test of the SQL retrieval path: a structured question should be
/// routed by SK function-calling to the SQL plugin and answered with a
/// <see cref="CitationSourceType.SqlRow"/> citation. Uses a fake
/// <see cref="ISqlRepository"/> (no real SQL Server) but a real Ollama model for
/// function calling. Skipped (or failed with <c>LOCALRAG_REQUIRE_INTEGRATION=1</c>)
/// when Ollama/Qdrant/models are unavailable.
/// </summary>
public class SqlEndToEndIntegrationTests
{
    private const string OllamaEndpoint = "http://localhost:11434";
    private const string EmbeddingModel = "nomic-embed-text";

    private readonly ITestOutputHelper _output;

    public SqlEndToEndIntegrationTests(ITestOutputHelper output) => _output = output;

    [SkippableFact(Skip = "SK function-calling requires a provider that supports native tool calling. The Ollama connector (1.79.0-alpha) does not support it yet (verified: the model describes the function but emits no tool call). Enable once a function-calling-capable provider is wired (Phase 9).")]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task Chat_RoutesToSqlFunction_AndReturnsSqlRowCitation()
    {
        var chatModel = Environment.GetEnvironmentVariable("LOCALRAG_TEST_CHAT_MODEL") ?? "mistral:7b-instruct-v0.3-q5_K_M";

        IntegrationGuard.Require(
            await IsTcpAvailableAsync(6334) &&
            await IsTcpAvailableAsync(11434) &&
            await IsOllamaModelAvailableAsync(chatModel) &&
            await IsOllamaModelAvailableAsync(EmbeddingModel),
            $"Qdrant, Ollama, or models ('{chatModel}', '{EmbeddingModel}') not available.");

        using var provider = BuildProvider(chatModel);
        var vectorStore = provider.GetRequiredService<IVectorStore>();
        await vectorStore.EnsureCollectionAsync();

        var orchestrator = provider.GetRequiredService<IChatOrchestrator>();

        var response = await orchestrator.GetResponseAsync(new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = "What is the status of order 123?" },
        });

        _output.WriteLine($"Answer: {response.Text}");
        foreach (var citation in response.Citations)
        {
            _output.WriteLine($"  Citation: [{citation.SourceType}] {citation.Label} -> {citation.Reference}");
        }

        Assert.False(string.IsNullOrWhiteSpace(response.Text));
        Assert.Contains(response.Citations, c => c.SourceType == CitationSourceType.SqlRow && c.Reference == "123");
    }

    private static ServiceProvider BuildProvider(string chatModel)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VectorStore:Host"] = "localhost",
                ["VectorStore:Port"] = "6334",
                ["VectorStore:CollectionName"] = $"sql_test_{Guid.NewGuid():N}",
                ["VectorStore:VectorSize"] = "768",
                ["Llm:ProviderKind"] = "Ollama",
                ["Llm:Endpoint"] = OllamaEndpoint,
                ["Llm:ModelId"] = chatModel,
                ["Llm:EmbeddingModelId"] = EmbeddingModel,
                ["SystemInstruction:InstructionText"] = "You are a helpful assistant that answers using available tools and cites structured data sources.",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddVectorStore(configuration);
        services.AddOrchestration(configuration);

        // Override the repository with a fake so no real SQL Server is required.
        services.AddSingleton<ISqlRepository>(
            new FakeRepository(new OrderRecord(123, "Acme Corp", new DateTime(2024, 1, 15), "Shipped", 1234.56m)));

        return services.BuildServiceProvider();
    }

    private static async Task<bool> IsTcpAvailableAsync(int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync("localhost", port, cts.Token);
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

    private sealed class FakeRepository : ISqlRepository
    {
        private readonly List<OrderRecord> _orders;

        public FakeRepository(params OrderRecord[] orders) => _orders = orders.ToList();

        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_orders.FirstOrDefault(o => o.OrderId == orderId));

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
            string customerName,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<OrderRecord>>(
                _orders.Where(o => o.CustomerName.Contains(customerName, StringComparison.OrdinalIgnoreCase)).ToList());

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(0L);

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
            string tableName, string keyColumn, long lastVersion, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ChangedRow>>(Array.Empty<ChangedRow>());

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
            string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<BlobRow>>(Array.Empty<BlobRow>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
            string tableName, string keyColumn, string sourceColumn, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }
}
