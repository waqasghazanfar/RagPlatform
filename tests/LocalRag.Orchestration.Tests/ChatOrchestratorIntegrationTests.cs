using System.Net.Sockets;
using System.Text.Json;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace LocalRag.Orchestration.Tests;

/// <summary>
/// End-to-end test of <see cref="IChatOrchestrator"/> against a real Ollama
/// instance. Skips (with a log message) when Ollama or the configured chat model
/// is not available, so the suite is safe on machines without a running Ollama.
/// </summary>
public class ChatOrchestratorIntegrationTests
{
    private const string OllamaEndpoint = "http://localhost:11434";
    private const int OllamaPort = 11434;
    private const string DefaultModel = "qwen2.5:0.5b";

    private readonly ITestOutputHelper _output;

    public ChatOrchestratorIntegrationTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task GetResponseAsync_ReturnsNonEmptyAnswer_WhenOllamaAndModelAvailable()
    {
        var model = Environment.GetEnvironmentVariable("LOCALRAG_TEST_CHAT_MODEL") ?? DefaultModel;

        if (!await IsOllamaAvailableAsync() || !await IsModelAvailableAsync(model))
        {
            _output.WriteLine($"SKIPPED: Ollama at {OllamaEndpoint} is not reachable, or model '{model}' is not pulled.");
            return;
        }

        using var provider = BuildServiceProvider(model);
        var orchestrator = provider.GetRequiredService<IChatOrchestrator>();

        var answer = await orchestrator.GetResponseAsync(new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = "Reply with exactly the word: hello" },
        });

        _output.WriteLine($"Ollama answer: {answer}");

        Assert.False(string.IsNullOrWhiteSpace(answer));
    }

    private static ServiceProvider BuildServiceProvider(string model)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:ProviderKind"] = "Ollama",
                ["Llm:Endpoint"] = OllamaEndpoint,
                ["Llm:ModelId"] = model,
                ["Llm:EmbeddingModelId"] = "nomic-embed-text",
                ["SystemInstruction:InstructionText"] = "You are a helpful assistant.",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOrchestration(configuration);
        return services.BuildServiceProvider();
    }

    private static async Task<bool> IsOllamaAvailableAsync()
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync("localhost", OllamaPort, cts.Token);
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
                .Any(m => m.GetProperty("name").GetString() == model);
        }
        catch
        {
            return false;
        }
    }
}
