using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Orchestration.Tests;

/// <summary>
/// Unit tests for the orchestration layer that require no network access.
/// </summary>
public class OrchestrationUnitTests
{
    [Fact]
    public async Task SystemInstructionProvider_ReturnsDefault_WhenNoInstructionConfigured()
    {
        using var provider = BuildProvider(instructionText: "   ");
        var sut = provider.GetRequiredService<ISystemInstructionProvider>();

        var result = await sut.GetCurrentAsync();

        Assert.False(string.IsNullOrWhiteSpace(result.InstructionText));
    }

    [Fact]
    public async Task SystemInstructionProvider_ReturnsConfiguredInstruction_WhenSet()
    {
        using var provider = BuildProvider(instructionText: "Be concise.");
        var sut = provider.GetRequiredService<ISystemInstructionProvider>();

        var result = await sut.GetCurrentAsync();

        Assert.Equal("Be concise.", result.InstructionText);
    }

    [Fact]
    public void KernelFactory_Throws_ForNonOllamaProvider()
    {
        var options = Options.Create(new LlmProviderOptions
        {
            ProviderKind = LlmProviderKind.OpenAiCompatible,
            Endpoint = "http://localhost:11434",
            ModelId = "some-model",
        });

        var factory = new KernelFactory(options, NullLogger<KernelFactory>.Instance);

        Assert.Throws<NotSupportedException>(() => factory.Build());
    }

    [Fact]
    public void KernelFactory_Throws_WhenEndpointMissing()
    {
        var options = Options.Create(new LlmProviderOptions
        {
            ProviderKind = LlmProviderKind.Ollama,
            Endpoint = " ",
            ModelId = "some-model",
        });

        var factory = new KernelFactory(options, NullLogger<KernelFactory>.Instance);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.Build());
        Assert.Contains("Endpoint", exception.Message);
    }

    private static ServiceProvider BuildProvider(string instructionText)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["SystemInstruction:InstructionText"] = instructionText,
            })
            .Build();

        var services = new ServiceCollection();
        services.Configure<SystemInstructionSettings>(
            configuration.GetSection(SystemInstructionSettings.SectionName));
        services.AddSingleton<ISystemInstructionProvider, ConfigurationSystemInstructionProvider>();

        return services.BuildServiceProvider();
    }
}
