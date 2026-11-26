using LocalRag.Ingestion.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class IngestionRoleRegistrationTests
{
    [Theory]
    [InlineData("All", typeof(QueuedAllIngestionRunner))]
    [InlineData("Detector", typeof(IngestionDetectorRunner))]
    [InlineData("Processor", typeof(IngestionQueueProcessor))]
    public void AddIngestion_RegistersRunnerForConfiguredRole(string role, Type runnerType)
    {
        var configuration = new ConfigurationManager
        {
            ["Ingestion:Role"] = role,
            ["State:ConnectionString"] = "Host=localhost;Database=localrag;Username=localrag",
            ["VectorStore:Host"] = "localhost",
            ["VectorStore:Port"] = "6334",
            ["VectorStore:CollectionName"] = "localrag",
            ["VectorStore:VectorSize"] = "768",
            ["VectorStore:Distance"] = "Cosine",
        };
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddIngestion(configuration);
        Assert.Equal(
            typeof(RoutedIngestionWorkItemProcessor),
            services.Single(descriptor => descriptor.ServiceType == typeof(IIngestionWorkItemProcessor)).ImplementationType);

        using var provider = services.BuildServiceProvider();
        var runner = provider.GetRequiredService<IIngestionRunner>();

        Assert.IsType(runnerType, runner);
    }
}
