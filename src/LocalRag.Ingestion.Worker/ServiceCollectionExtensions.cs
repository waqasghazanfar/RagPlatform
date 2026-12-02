using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// DI registration for the ingestion worker. Registers the SQL repository, sync
/// state, document parsing, vector store, the OpenAI-compatible embedding adapter,
/// and the pipelines + runner. The worker does not depend on Semantic Kernel.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIngestion(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(IngestionOptions.SectionName);
        services.Configure<IngestionOptions>(section);
        var llmSection = configuration.GetSection(LlmProviderOptions.SectionName);
        services.AddOptions<LlmProviderOptions>()
            .Bind(llmSection)
            .PostConfigure(options => ApplyLegacyEmbeddingSettings(options, configuration))
            .Validate(options => options.ProviderKind != LlmProviderKind.Anthropic, "Llm:ProviderKind Anthropic is not supported by the ingestion worker.")
            .Validate(options => Uri.TryCreate(options.EmbeddingEndpoint, UriKind.Absolute, out var endpoint) &&
                (endpoint.Scheme == Uri.UriSchemeHttp || endpoint.Scheme == Uri.UriSchemeHttps),
                "Llm:Embedding:Endpoint must be an absolute HTTP or HTTPS URI.")
            .Validate(options => !string.IsNullOrWhiteSpace(options.EmbeddingModel), "Llm:Embedding:ModelId is required.")
            .Validate(options => options.EmbeddingRequestTimeout > TimeSpan.Zero, "Llm:Embedding:RequestTimeout must be positive.")
            .ValidateOnStart();

        var options = section.Get<IngestionOptions>() ?? new IngestionOptions();

        services.AddSqlRepository(configuration);
        services.AddSyncState(
            configuration["State:ConnectionString"] ?? "",
            configuration["State:PasswordFile"]);
        services.Replace(ServiceDescriptor.Singleton<ISqlConnectionStringProvider>(sp => new DbSqlConnectionStringProvider(
            sp.GetRequiredService<IAdminSettingsStore>(),
            new ConfiguredSqlConnectionStringProvider(sp.GetRequiredService<IOptions<SqlRepositoryOptions>>()).ConnectionString)));
        services.AddDocumentParsing();
        services.AddVectorStore(configuration);

        var openTelemetry = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(configuration["OTEL_SERVICE_NAME"] ?? "localrag-ingestion"))
            .WithTracing(tracing => tracing
                .AddHttpClientInstrumentation(options => options.EnrichWithHttpRequestMessage = (activity, request) =>
                {
                    if (request.RequestUri is { } uri)
                    {
                        LocalRagTelemetry.RedactHttpUrl(activity, uri);
                    }
                })
                .AddSqlClientInstrumentation(options => options.RecordException = false)
                .AddSource("Microsoft.SemanticKernel*")
                .AddSource("Grpc.Net.Client")
                .AddSource(LocalRagTelemetry.ActivitySourceName))
            .WithMetrics(metrics => metrics
                .AddHttpClientInstrumentation()
                .AddSqlClientInstrumentation()
                .AddMeter("Microsoft.SemanticKernel*")
                .AddMeter(LocalRagTelemetry.MeterName));
        ConfigureOtlpExporter(openTelemetry, configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        var legacyEmbeddingTimeout = configuration.GetValue<TimeSpan>("Llm:RequestTimeout", TimeSpan.FromMinutes(5));
        var embeddingTimeout = configuration.GetValue<TimeSpan>("Llm:Embedding:RequestTimeout", legacyEmbeddingTimeout);
        services.AddHttpClient("Embedding")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = embeddingTimeout;
                options.AttemptTimeout.Timeout = embeddingTimeout;
                options.CircuitBreaker.SamplingDuration = embeddingTimeout + embeddingTimeout;
                options.Retry.DisableForUnsafeHttpMethods();
            });
        services.AddHttpClient<UrlIngestionPipeline>("SourceFiles")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(200);
            });
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(sp =>
        {
            var modelOptions = sp.GetRequiredService<IOptions<LlmProviderOptions>>().Value;
            var endpoint = LlmProviderOptions.NormalizeEndpoint(modelOptions.ProviderKind, modelOptions.EmbeddingEndpoint);
            var client = sp.GetRequiredService<IHttpClientFactory>().CreateClient("Embedding");
            client.Timeout = modelOptions.EmbeddingRequestTimeout;
            var apiKey = string.IsNullOrWhiteSpace(modelOptions.EmbeddingApiKey) ? "ollama" : modelOptions.EmbeddingApiKey;
            var openAiClient = new OpenAIClient(
                new ApiKeyCredential(apiKey),
                new OpenAIClientOptions
                {
                    Endpoint = new Uri(endpoint),
                    Transport = new HttpClientPipelineTransport(client),
                });
            return openAiClient.GetEmbeddingClient(modelOptions.EmbeddingModel).AsIEmbeddingGenerator();
        });
        services.AddSingleton<ITextEmbedder, OpenAiTextEmbedder>();

        services.AddSingleton<ChunkEmbedder>(sp => new ChunkEmbedder(
            sp.GetRequiredService<TextChunker>(),
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IVectorStore>(),
            options.EmbeddingBatchSize));
        services.AddSingleton<BlobIngestionPipeline>();
        services.AddSingleton<UrlIngestionPipeline>();
        services.AddSingleton<IValidateOptions<IngestionOptions>, IngestionOptionsValidator>();
        services.AddOptions<IngestionOptions>().ValidateOnStart();
        services.AddSingleton<FileSourceRegistry>();
        services.AddHttpClient(FileDownloader.HttpClientName)
            .ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                // Redirects are followed by FileDownloader, only to allowed hosts; no cookies are kept between files.
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.All,
            })
            .AddStandardResilienceHandler(options =>
            {
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(5);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(200);
            });
        services.AddSingleton<FileDownloader>();
        services.AddSingleton<FileLinkIngestionPipeline>();
        services.AddSingleton<SqlRecordIngestionPipeline>();
        services.AddSingleton<IIngestionWorkItemProcessor, RoutedIngestionWorkItemProcessor>();
        services.AddSingleton<IngestionQueueProcessor>();
        services.AddSingleton<IngestionDetectorRunner>();
        services.AddSingleton<PendingCommandProcessor>();
        services.AddSingleton<UploadedDocumentRunner>();
        services.AddSingleton<WorkerActivity>();

        services.AddSingleton<IIngestionSourceProvider>(sp => new DbIngestionSourceProvider(
            sp.GetRequiredService<IAdminSettingsStore>(),
            options.Sources));

        switch (options.Role)
        {
            case IngestionWorkerRole.All:
                services.AddSingleton<IIngestionRunner, QueuedAllIngestionRunner>();
                break;
            case IngestionWorkerRole.Detector:
                services.AddSingleton<IIngestionRunner>(sp => sp.GetRequiredService<IngestionDetectorRunner>());
                break;
            case IngestionWorkerRole.Processor:
                services.AddSingleton<IIngestionRunner>(sp => new QueuedAllIngestionRunner(
                    sp.GetRequiredService<UploadedDocumentRunner>().RunOnceAsync,
                    sp.GetRequiredService<IngestionQueueProcessor>().RunOnceAsync));
                break;
        }

        services.AddSingleton<InitializationCommand>();

        return services;
    }

    private static void ApplyLegacyEmbeddingSettings(LlmProviderOptions options, IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(options.Embedding.Endpoint))
        {
            if (!string.IsNullOrWhiteSpace(options.Endpoint))
            {
                options.Embedding.Endpoint = options.Endpoint;
            }
            else if (!string.IsNullOrWhiteSpace(configuration[$"{IngestionOptions.SectionName}:OllamaEndpoint"]))
            {
                options.Embedding.Endpoint = LlmProviderOptions.NormalizeEndpoint(
                    LlmProviderKind.Ollama,
                    configuration[$"{IngestionOptions.SectionName}:OllamaEndpoint"]!);
            }
            else
            {
                options.Embedding.Endpoint = "http://localhost:11434/v1";
            }
        }

        if (string.IsNullOrWhiteSpace(options.Embedding.ModelId))
        {
            options.Embedding.ModelId = !string.IsNullOrWhiteSpace(configuration[$"{IngestionOptions.SectionName}:EmbeddingModel"])
                ? configuration[$"{IngestionOptions.SectionName}:EmbeddingModel"]!
                : options.EmbeddingModelId;
        }
    }

    private static void ConfigureOtlpExporter(OpenTelemetryBuilder openTelemetry, string? endpointValue)
    {
        if (string.IsNullOrWhiteSpace(endpointValue))
        {
            return;
        }

        if (!Uri.TryCreate(endpointValue, UriKind.Absolute, out var endpoint) ||
            (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException("OTEL_EXPORTER_OTLP_ENDPOINT must be an absolute HTTP or HTTPS URI.");
        }

        openTelemetry.WithTracing(tracing => tracing.AddOtlpExporter(options => options.Endpoint = endpoint));
        openTelemetry.WithMetrics(metrics => metrics.AddOtlpExporter(options => options.Endpoint = endpoint));
    }
}
