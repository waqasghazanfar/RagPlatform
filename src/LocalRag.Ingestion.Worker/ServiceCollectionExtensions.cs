using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http.Resilience;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// DI registration for the ingestion worker. Registers the SQL repository, sync
/// state, document parsing, vector store, the Ollama embedder, and the pipelines
/// + runner. Uses its own lightweight Ollama HTTP client (no Semantic Kernel).
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddIngestion(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(IngestionOptions.SectionName);
        services.Configure<IngestionOptions>(section);

        var options = section.Get<IngestionOptions>() ?? new IngestionOptions();

        services.AddSqlRepository(configuration);
        services.AddSyncState(
            configuration["State:ConnectionString"] ?? "",
            configuration["State:PasswordFile"]);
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

        services.AddHttpClient("Embedding")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(200);
                options.Retry.DisableForUnsafeHttpMethods();
            });
        services.AddHttpClient<UrlIngestionPipeline>("SourceFiles")
            .AddStandardResilienceHandler(options =>
            {
                options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(100);
                options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(200);
            });
        services.AddSingleton<HttpClient>(sp =>
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("Embedding"));
        services.AddSingleton<ITextEmbedder>(sp =>
            new OllamaTextEmbedder(
                sp.GetRequiredService<HttpClient>(),
                options.OllamaEndpoint,
                options.EmbeddingModel));

        services.AddSingleton<ChunkEmbedder>(sp => new ChunkEmbedder(
            sp.GetRequiredService<TextChunker>(),
            sp.GetRequiredService<ITextEmbedder>(),
            sp.GetRequiredService<IVectorStore>(),
            options.EmbeddingBatchSize));
        services.AddSingleton<BlobIngestionPipeline>();
        services.AddSingleton<UrlIngestionPipeline>();
        services.AddSingleton<IIngestionWorkItemProcessor, RoutedIngestionWorkItemProcessor>();
        services.AddSingleton<IngestionQueueProcessor>();
        services.AddSingleton<PendingCommandProcessor>();

        services.AddSingleton<IIngestionSourceProvider>(sp => new DbIngestionSourceProvider(
            sp.GetRequiredService<IAdminSettingsStore>(),
            options.Sources));

        switch (options.Role)
        {
            case IngestionWorkerRole.All:
                services.AddSingleton<IIngestionRunner, IngestionRunner>();
                break;
            case IngestionWorkerRole.Detector:
                services.AddSingleton<IIngestionRunner, IngestionDetectorRunner>();
                break;
            case IngestionWorkerRole.Processor:
                services.AddSingleton<IIngestionRunner, IngestionQueueProcessor>();
                break;
        }

        services.AddSingleton<InitializationCommand>();

        return services;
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
