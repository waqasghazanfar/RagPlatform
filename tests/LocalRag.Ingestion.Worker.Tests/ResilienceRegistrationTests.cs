using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class ResilienceRegistrationTests
{
    [Fact]
    public void AddIngestion_RegistersUsableResilienceClients()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["State:ConnectionString"] = "Host=localhost;Database=localrag;Username=localrag",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIngestion(configuration);

        using var provider = services.BuildServiceProvider();
        var clientFactory = provider.GetRequiredService<IHttpClientFactory>();
        using var sourceFilesClient = clientFactory.CreateClient("SourceFiles");
        using var embeddingClient = clientFactory.CreateClient("Embedding");

        Assert.Equal(Timeout.InfiniteTimeSpan, sourceFilesClient.Timeout);
        Assert.Equal(Timeout.InfiniteTimeSpan, embeddingClient.Timeout);
    }
}
