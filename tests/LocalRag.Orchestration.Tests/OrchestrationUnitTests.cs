using System.ClientModel;
using System.ClientModel.Primitives;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using OpenAI;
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
    public void KernelFactory_Throws_ForAnthropicProvider()
    {
        var options = Options.Create(new LlmProviderOptions
        {
            ProviderKind = LlmProviderKind.Anthropic,
            Endpoint = "https://example.test/v1",
            ModelId = "some-model",
        });

        var factory = CreateKernelFactory(options);

        Assert.Throws<NotSupportedException>(() => factory.Build());
    }

    [Fact]
    public void KernelFactory_Builds_OpenAiCompatibleProvider()
    {
        var options = Options.Create(new LlmProviderOptions
        {
            Endpoint = "http://localhost:11434/v1",
            ModelId = "some-model",
        });

        var factory = CreateKernelFactory(options);

        var kernel = factory.Build();

        Assert.NotNull(kernel.GetRequiredService<Microsoft.SemanticKernel.ChatCompletion.IChatCompletionService>());
        Assert.NotNull(kernel.GetRequiredService<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>>());
    }

    [Fact]
    public void BuildExecutionSettings_SetsTypedReasoningEffortAndLimits()
    {
        var settings = ChatOrchestrator.BuildExecutionSettings(new LlmProviderOptions
        {
            Endpoint = "http://localhost:11434/v1",
            ModelId = "model",
            ReasoningEffort = "none",
        });

        Assert.Equal(0.2, settings.Temperature);
        Assert.Equal(1024, settings.MaxTokens);
        Assert.Equal("none", settings.ReasoningEffort?.ToString());
    }

    [Fact]
    public void BuildExecutionSettings_LeavesReasoningEffortUnsetWhenEmpty()
    {
        var settings = ChatOrchestrator.BuildExecutionSettings(new LlmProviderOptions
        {
            Endpoint = "http://localhost:11434/v1",
            ModelId = "model",
            ReasoningEffort = null,
        });

        Assert.Null(settings.ReasoningEffort);
    }

    [Fact]
    public void GetSqlFunctions_ExcludesFunctionsFromOtherPlugins()
    {
        var kernel = Kernel.CreateBuilder().Build();
        var sqlFunction = KernelFunctionFactory.CreateFromMethod(() => "order", functionName: "GetOrderById");
        var ragFunction = KernelFunctionFactory.CreateFromMethod(() => "search", functionName: "SearchKnowledgeBase");
        kernel.Plugins.Add(KernelPluginFactory.CreateFromFunctions("Sql", [sqlFunction]));
        kernel.Plugins.Add(KernelPluginFactory.CreateFromFunctions("Rag", [ragFunction]));

        var functions = ChatOrchestrator.GetSqlFunctions(kernel);

        Assert.Collection(functions, function => Assert.Equal("GetOrderById", function.Name));
    }

    [Fact]
    public void NormalizeEndpoint_AppendsV1OnlyForLegacyOllamaAlias()
    {
        Assert.Equal("http://x:11434/v1", LlmProviderOptions.NormalizeEndpoint(LlmProviderKind.Ollama, "http://x:11434"));
        Assert.Equal("http://x:11434/v1", LlmProviderOptions.NormalizeEndpoint(LlmProviderKind.Ollama, "http://x:11434/v1"));
        Assert.Equal("http://x:11434", LlmProviderOptions.NormalizeEndpoint(LlmProviderKind.OpenAiCompatible, "http://x:11434"));
    }

    [Fact]
    public void LlmProviderOptionsValidator_RejectsInvalidEndpointAndReasoningEffort()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:Endpoint"] = "file:///bad",
                ["Llm:ModelId"] = "model",
                ["Llm:ReasoningEffort"] = "extreme",
            })
            .Build();
        services.AddOrchestration(configuration);
        using var provider = services.BuildServiceProvider();

        var exception = Assert.Throws<OptionsValidationException>(
            () => provider.GetRequiredService<IOptions<LlmProviderOptions>>().Value);

        Assert.Contains(exception.Failures, failure => failure.Contains("HTTP or HTTPS", StringComparison.Ordinal));
        Assert.Contains(exception.Failures, failure => failure.Contains("ReasoningEffort", StringComparison.Ordinal));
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

        var factory = CreateKernelFactory(options);

        var exception = Assert.Throws<InvalidOperationException>(() => factory.Build());
        Assert.Contains("Endpoint", exception.Message);
    }

    private static KernelFactory CreateKernelFactory(IOptions<LlmProviderOptions> options)
    {
        var openAiClient = new OpenAIClient(
            new ApiKeyCredential("ollama"),
            new OpenAIClientOptions
            {
                Endpoint = new Uri("http://localhost:11434/v1"),
                Transport = new HttpClientPipelineTransport(new HttpClient()),
            });
        var embeddingBuilder = Kernel.CreateBuilder();
#pragma warning disable SKEXP0010
        embeddingBuilder.AddOpenAIEmbeddingGenerator(
            "nomic-embed-text",
            openAiClient,
            dimensions: null);
#pragma warning restore SKEXP0010

        return new KernelFactory(
            options,
            new TestHttpClientFactory(),
            embeddingBuilder.Build().GetRequiredService<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>>(),
            NullLogger<KernelFactory>.Instance);
    }

    private sealed class TestHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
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
