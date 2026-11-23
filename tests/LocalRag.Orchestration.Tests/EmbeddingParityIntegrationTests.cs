using System.Net.Http.Json;
using System.Text.Json;
using LocalRag.Orchestration;
using LocalRag.Shared;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.Orchestration.Tests;

public sealed class EmbeddingParityIntegrationTests
{
    private const string EmbeddingModel = "nomic-embed-text";
    private const string DefaultOllamaEndpoint = "http://localhost:11434";

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task WebOpenAiEmbedding_MatchesOllamaNativeEmbedding()
    {
        var baseEndpoint = Environment.GetEnvironmentVariable("LOCALRAG_OLLAMA_ENDPOINT") ?? DefaultOllamaEndpoint;
        IntegrationGuard.Require(
            await IsEmbeddingModelAvailableAsync(baseEndpoint),
            $"Ollama or embedding model '{EmbeddingModel}' is unavailable at '{baseEndpoint}'.");

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:ProviderKind"] = "OpenAiCompatible",
                ["Llm:Chat:Endpoint"] = $"{baseEndpoint.TrimEnd('/')}/v1",
                ["Llm:Chat:ModelId"] = "mistral",
                ["Llm:Embedding:Endpoint"] = $"{baseEndpoint.TrimEnd('/')}/v1",
                ["Llm:Embedding:ModelId"] = EmbeddingModel,
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOrchestration(configuration);
        using var provider = services.BuildServiceProvider();
        var generator = provider.GetRequiredService<IEmbeddingGenerator<string, Embedding<float>>>();
        const string text = "Embedding parity check for a shared RAG document.";

        var webEmbedding = (await generator.GenerateAsync([text]))[0].Vector.ToArray();
        var nativeEmbedding = await GetNativeEmbeddingAsync(baseEndpoint, text);
        var similarity = CosineSimilarity(webEmbedding, nativeEmbedding);

        Assert.True(
            similarity >= 0.9999,
            $"The OpenAI-compatible and native embeddings differ (cosine similarity {similarity:F6}).");
    }

    private static async Task<float[]> GetNativeEmbeddingAsync(string baseEndpoint, string text)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var response = await http.PostAsJsonAsync(
            $"{baseEndpoint.TrimEnd('/')}/api/embed",
            new { model = EmbeddingModel, input = new[] { text } });
        response.EnsureSuccessStatusCode();

        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync());
        return document.RootElement
            .GetProperty("embeddings")[0]
            .EnumerateArray()
            .Select(value => value.GetSingle())
            .ToArray();
    }

    private static async Task<bool> IsEmbeddingModelAvailableAsync(string baseEndpoint)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var json = await http.GetStringAsync($"{baseEndpoint.TrimEnd('/')}/api/tags");
            using var document = JsonDocument.Parse(json);
            return document.RootElement
                .GetProperty("models")
                .EnumerateArray()
                .Select(model => model.GetProperty("name").GetString())
                .Any(name => name == EmbeddingModel || name == $"{EmbeddingModel}:latest");
        }
        catch (HttpRequestException)
        {
            return false;
        }
        catch (TaskCanceledException)
        {
            return false;
        }
    }

    private static double CosineSimilarity(IReadOnlyList<float> left, IReadOnlyList<float> right)
    {
        if (left.Count != right.Count || left.Count == 0)
        {
            throw new InvalidOperationException("Embedding vectors must have the same nonzero length.");
        }

        double dot = 0;
        double leftMagnitude = 0;
        double rightMagnitude = 0;
        for (var index = 0; index < left.Count; index++)
        {
            dot += left[index] * right[index];
            leftMagnitude += left[index] * left[index];
            rightMagnitude += right[index] * right[index];
        }

        if (leftMagnitude == 0 || rightMagnitude == 0)
        {
            throw new InvalidOperationException("Embedding vectors must be nonzero.");
        }

        return dot / (Math.Sqrt(leftMagnitude) * Math.Sqrt(rightMagnitude));
    }
}
