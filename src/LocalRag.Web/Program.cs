using System.Diagnostics;
using System.Net;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Orchestration;
using LocalRag.Web;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);

// dotnet run serves framework and package assets (for example _framework/blazor.server.js) only in
// Development by default; this also covers host profiles such as AdventureWorks. Published output
// (the container image) has no build manifest, so the call has no effect there.
builder.WebHost.UseStaticWebAssets();

var trustedProxyAddresses = builder.Configuration
    .GetSection("ForwardedHeaders:KnownProxies")
    .Get<string[]>() ?? [];
var trustedProxyIps = trustedProxyAddresses.Select(IPAddress.Parse).ToArray();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardLimit = 1;
    if (trustedProxyIps.Length == 0)
    {
        options.ForwardedHeaders = ForwardedHeaders.None;
        return;
    }

    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
    foreach (var trustedProxyIp in trustedProxyIps)
    {
        options.KnownProxies.Add(trustedProxyIp);
    }
});

builder.Services.AddRazorPages();
builder.Services.AddServerSideBlazor()
    .AddCircuitOptions(options =>
    {
        options.DisconnectedCircuitMaxRetained = 1000;
        options.DisconnectedCircuitRetentionPeriod = TimeSpan.FromMinutes(3);
    });

var stateConnectionString = builder.Configuration["State:ConnectionString"] ?? "";
var statePasswordFile = builder.Configuration["State:PasswordFile"];

builder.Services.AddSyncState(stateConnectionString, statePasswordFile);
builder.Services.AddHostedService<ConversationRetentionService>();
builder.Services.AddVectorStore(builder.Configuration);
builder.Services.AddOrchestration(builder.Configuration);
builder.Services.AddHttpClient("LlmHealth", client => client.Timeout = TimeSpan.FromSeconds(5));

var healthChecks = builder.Services.AddHealthChecks()
    .AddCheck("self", static () => HealthCheckResult.Healthy(), tags: ["live"])
    .AddCheck<SyncStateHealthCheck>("sync-state", tags: ["ready"], timeout: TimeSpan.FromSeconds(5))
    .AddCheck<QdrantHealthCheck>("qdrant", tags: ["ready"], timeout: TimeSpan.FromSeconds(5))
    .AddCheck<LlmEndpointHealthCheck>("llm", tags: ["ready"], timeout: TimeSpan.FromSeconds(5))
    .AddCheck<SqlServerHealthCheck>("sql", tags: ["ready"], timeout: TimeSpan.FromSeconds(5));

var openTelemetry = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService(builder.Configuration["OTEL_SERVICE_NAME"] ?? "localrag-web"))
    .WithTracing(tracing => tracing
        .AddAspNetCoreInstrumentation()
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
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddSqlClientInstrumentation()
        .AddMeter("Microsoft.SemanticKernel*")
        .AddMeter(LocalRagTelemetry.MeterName));
ConfigureOtlpExporter(openTelemetry, builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

var app = builder.Build();

if (string.IsNullOrWhiteSpace(builder.Configuration["Sql:ConnectionString"]))
{
    app.Logger.LogWarning(
        "Sql:ConnectionString is empty; SQL tools stay disabled until a read-only connection string is saved on the Admin page.");
}

app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}
else
{
    app.UseExceptionHandler("/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

if (builder.Configuration.GetValue("Web:UseHttpsRedirection", true))
{
    app.UseHttpsRedirection();
}
app.UseStaticFiles();

app.UseRouting();

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live"),
    ResponseWriter = static (context, report) => context.Response.WriteAsync(report.Status.ToString()),
});
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = static (context, report) => context.Response.WriteAsync(report.Status.ToString()),
});
app.MapBlazorHub();
app.MapRazorPages();
app.MapFallbackToPage("/_Host");

await app.RunAsync();

static void ConfigureOtlpExporter(OpenTelemetryBuilder openTelemetry, string? endpointValue)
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
