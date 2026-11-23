using System.Net;
using System.Net.Http.Headers;
using LocalRag.Ingestion.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class EmbeddingRegistrationTests
{
    [Fact]
    public async Task AddIngestion_UsesConfiguredEmbeddingEndpointModelKeyAndTimeout()
    {
        var handler = new CapturingHandler();
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Llm:ProviderKind"] = "OpenAiCompatible",
            ["Llm:Embedding:Endpoint"] = "https://embedding.example.test/v1",
            ["Llm:Embedding:ModelId"] = "embed-v2",
            ["Llm:Embedding:ApiKey"] = "embedding-secret",
            ["Llm:Embedding:RequestTimeout"] = "00:00:17",
            ["Ingestion:Role"] = "Processor",
            ["State:ConnectionString"] = "Host=localhost;Database=localrag;Username=localrag;Password=test",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIngestion(configuration);
        services.AddSingleton<IHttpClientFactory>(new SingleClientFactory(handler));
        using var provider = services.BuildServiceProvider();

        var embeddings = await provider.GetRequiredService<ITextEmbedder>().EmbedAsync(["text"]);

        Assert.Equal(new[] { 1f, 2f, 3f }, Assert.Single(embeddings));
        Assert.Equal(new Uri("https://embedding.example.test/v1/embeddings"), handler.RequestUri);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "embedding-secret"), handler.Authorization);
        Assert.Contains("embed-v2", handler.RequestBody, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(17), provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<LocalRag.Shared.LlmProviderOptions>>().Value.EmbeddingRequestTimeout);
    }

    [Fact]
    public void AddIngestion_MapsLegacyOllamaSettingsToOpenAiCompatibleEmbeddingEndpoint()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Ingestion:OllamaEndpoint"] = "http://legacy-ollama:11434",
            ["Ingestion:EmbeddingModel"] = "legacy-embed",
            ["State:ConnectionString"] = "Host=localhost;Database=localrag;Username=localrag;Password=test",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIngestion(configuration);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<LocalRag.Shared.LlmProviderOptions>>().Value;

        Assert.Equal("http://legacy-ollama:11434/v1", options.EmbeddingEndpoint);
        Assert.Equal("legacy-embed", options.EmbeddingModel);
    }

    private sealed class CapturingHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public string RequestBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"object\":\"list\",\"data\":[{\"object\":\"embedding\",\"index\":0,\"embedding\":[1,2,3]}],\"model\":\"embed-v2\"}"),
            };
        }
    }

    private sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
