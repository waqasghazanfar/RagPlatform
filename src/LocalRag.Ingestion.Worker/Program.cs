using LocalRag.Ingestion.Worker;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddIngestion(builder.Configuration);
var initMode = args.Length == 1 && string.Equals(args[0], "--init", StringComparison.Ordinal);
if (!initMode)
{
    builder.Services.AddHostedService<IngestionBackgroundService>();
    builder.Services.AddHealthChecks()
        .AddCheck("self", static () => HealthCheckResult.Healthy(), tags: ["live"]);
}

await using var app = builder.Build();
if (initMode)
{
    await app.Services.GetRequiredService<InitializationCommand>().RunAsync();
    return;
}

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live"),
    ResponseWriter = static (context, report) => context.Response.WriteAsync(report.Status.ToString()),
});

await app.RunAsync();
