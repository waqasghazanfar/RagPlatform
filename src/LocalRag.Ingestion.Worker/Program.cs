using LocalRag.Ingestion.Worker;
using LocalRag.SyncState;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

var initMode = args.Length == 1 && string.Equals(args[0], "--init", StringComparison.Ordinal);
var importSqliteMode = args.Length > 0 && string.Equals(args[0], "--import-sqlite", StringComparison.Ordinal);
if (importSqliteMode && args.Length != 2)
{
    throw new ArgumentException("Usage: LocalRag.Ingestion.Worker --import-sqlite <path-to-sqlite-database>");
}

var builder = WebApplication.CreateBuilder(importSqliteMode ? Array.Empty<string>() : args);

builder.Services.AddIngestion(builder.Configuration);
if (!initMode && !importSqliteMode)
{
    builder.Services.AddHostedService<IngestionBackgroundService>();
    builder.Services.AddHostedService<WorkerHeartbeatService>();
    builder.Services.AddHealthChecks()
        .AddCheck("self", static () => HealthCheckResult.Healthy(), tags: ["live"]);
}

await using var app = builder.Build();
if (initMode)
{
    await app.Services.GetRequiredService<InitializationCommand>().RunAsync();
    return;
}

if (importSqliteMode)
{
    await app.Services.GetRequiredService<IStateDatabaseInitializer>().InitializeAsync();
    var result = await app.Services.GetRequiredService<ISqliteStateImporter>().ImportAsync(args[1]);
    app.Logger.LogInformation(
        "Imported SQLite state: {AdminSettings} admin settings, {TableSyncStates} table watermarks, {UrlSyncStates} URL states, {PendingCommands} commands and {DataProtectionKeys} Data Protection keys.",
        result.AdminSettings,
        result.TableSyncStates,
        result.UrlSyncStates,
        result.PendingCommands,
        result.DataProtectionKeys);
    return;
}

var workerRole = app.Services.GetRequiredService<IOptions<IngestionOptions>>().Value.Role;
if (!Enum.IsDefined(workerRole))
{
    throw new InvalidOperationException($"Ingestion:Role '{workerRole}' is not supported.");
}

app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live"),
    ResponseWriter = static (context, report) => context.Response.WriteAsync(report.Status.ToString()),
});

await app.RunAsync();
