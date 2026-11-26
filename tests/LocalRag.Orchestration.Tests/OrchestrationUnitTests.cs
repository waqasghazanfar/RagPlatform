using System.ClientModel;
using System.ClientModel.Primitives;
using LocalRag.Plugins.Sql;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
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
    public void BuildChatHistory_KeepsSystemPromptAndLatestUser_AndTrimsOldMessagesToBudget()
    {
        var history = new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = new string('a', 200) },
            new ChatMessage { Role = ChatRole.Assistant, Content = new string('b', 200) },
            new ChatMessage { Role = ChatRole.User, Content = "latest question" },
        };

        var chatHistory = ChatOrchestrator.BuildChatHistory(
            "system instruction and retrieved context",
            history,
            maxOutputTokens: 10,
            out var removedMessageCount,
            contextWindowTokens: 60,
            toolSchemaAllowanceTokens: 10);

        Assert.Equal(2, removedMessageCount);
        Assert.Equal("system instruction and retrieved context", chatHistory[0].Content);
        Assert.Contains(chatHistory, message => message.Content == "latest question");
        Assert.DoesNotContain(chatHistory, message => message.Content == new string('a', 200));
    }

    [Fact]
    public void BuildSystemPrompt_AddsGroundingClauseOnlyWhenNothingWasRetrieved()
    {
        var empty = ChatOrchestrator.BuildSystemPrompt("Base.", "", sqlToolsAvailable: false);
        var emptyWithSql = ChatOrchestrator.BuildSystemPrompt("Base.", " ", sqlToolsAvailable: true);
        var retrieved = ChatOrchestrator.BuildSystemPrompt("Base.", "[1] Doc: fact", sqlToolsAvailable: false);

        Assert.EndsWith(ChatOrchestrator.NoContextInstruction, empty, StringComparison.Ordinal);
        Assert.EndsWith(ChatOrchestrator.NoContextWithSqlInstruction, emptyWithSql, StringComparison.Ordinal);
        Assert.DoesNotContain("No knowledge-base passages", retrieved, StringComparison.Ordinal);
        Assert.Contains("[1] Doc: fact", retrieved, StringComparison.Ordinal);
        Assert.Contains("Do not infer missing order data or the meaning of an unmapped status code", emptyWithSql, StringComparison.Ordinal);
        Assert.All([empty, emptyWithSql, retrieved], prompt =>
            Assert.Contains(ChatOrchestrator.AnswerLanguageInstruction, prompt, StringComparison.Ordinal));
    }

    [Fact]
    public void ShouldRequireSqlTool_ForOrderQuestionsAndContextualFollowUps()
    {
        Assert.True(ChatOrchestrator.ShouldRequireSqlTool(new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = "What is the status of order 123?" },
        }));
        Assert.True(ChatOrchestrator.ShouldRequireSqlTool(new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = "ما حالة الطلب ١٢٣؟" },
        }));
        Assert.True(ChatOrchestrator.ShouldRequireSqlTool(new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = "What is the status of order 123?" },
            new ChatMessage { Role = ChatRole.Assistant, Content = "It is shipped." },
            new ChatMessage { Role = ChatRole.User, Content = "What was its total?" },
        }));
        Assert.False(ChatOrchestrator.ShouldRequireSqlTool(new[]
        {
            new ChatMessage { Role = ChatRole.User, Content = "When did WidgetPro 3000 launch?" },
        }));
    }

    [Fact]
    public void SqlAutoFunctionInvocationFilter_StopsAfterThreeRounds()
    {
        Assert.False(SqlAutoFunctionInvocationFilter.ShouldTerminate(0));
        Assert.False(SqlAutoFunctionInvocationFilter.ShouldTerminate(2));
        Assert.True(SqlAutoFunctionInvocationFilter.ShouldTerminate(3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SqlAutoFunctionInvocationFilter_InvokesNext_WithOptionalArguments(bool hasArguments)
    {
        var kernel = Kernel.CreateBuilder().Build();
        var function = KernelFunctionFactory.CreateFromMethod(() => "result", functionName: "Test");
        var context = new AutoFunctionInvocationContext(
            kernel, function, new FunctionResult(function), new ChatHistory(), new ChatMessageContent())
        {
            Arguments = hasArguments ? new KernelArguments { ["id"] = 123 } : null,
        };
        var filter = new SqlAutoFunctionInvocationFilter(NullLogger<SqlAutoFunctionInvocationFilter>.Instance);
        var invoked = false;

        await filter.OnAutoFunctionInvocationAsync(context, _ =>
        {
            invoked = true;
            return Task.CompletedTask;
        });

        Assert.True(invoked);
        Assert.False(context.Terminate);
    }

    [Fact]
    public async Task AddOrchestration_ResolvesNoSqlConnection_WhenNeitherConfiguredNorSaved()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Llm:Endpoint"] = "http://localhost:11434/v1",
                ["Llm:ModelId"] = "qwen3:8b",
                ["Llm:EnableFunctionCalling"] = "true",
                ["Sql:ConnectionString"] = "",
            })
            .Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOrchestration(configuration);
        using var provider = services.BuildServiceProvider();

        var connectionStrings = provider.GetRequiredService<ISqlConnectionStringProvider>();

        Assert.IsType<LocalRag.SyncState.DbSqlConnectionStringProvider>(connectionStrings);
        Assert.Null(await connectionStrings.GetConnectionStringAsync());
    }

    [Fact]
    public void LlmProviderOptions_BindsIndependentChatAndEmbeddingSettings()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Llm:Chat:Endpoint"] = "https://chat.example.test/v1",
            ["Llm:Chat:ModelId"] = "chat-model",
            ["Llm:Chat:ApiKey"] = "chat-key",
            ["Llm:Chat:RequestTimeout"] = "00:01:00",
            ["Llm:Embedding:Endpoint"] = "https://embed.example.test/v1",
            ["Llm:Embedding:ModelId"] = "embedding-model",
            ["Llm:Embedding:ApiKey"] = "embedding-key",
            ["Llm:Embedding:RequestTimeout"] = "00:02:00",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddOrchestration(configuration);
        using var provider = services.BuildServiceProvider();

        var options = provider.GetRequiredService<IOptions<LlmProviderOptions>>().Value;

        Assert.Equal("https://chat.example.test/v1", options.ChatEndpoint);
        Assert.Equal("chat-model", options.ChatModelId);
        Assert.Equal("chat-key", options.ChatApiKey);
        Assert.Equal(TimeSpan.FromMinutes(1), options.ChatRequestTimeout);
        Assert.Equal("https://embed.example.test/v1", options.EmbeddingEndpoint);
        Assert.Equal("embedding-model", options.EmbeddingModel);
        Assert.Equal("embedding-key", options.EmbeddingApiKey);
        Assert.Equal(TimeSpan.FromMinutes(2), options.EmbeddingRequestTimeout);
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
            "bge-m3",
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
