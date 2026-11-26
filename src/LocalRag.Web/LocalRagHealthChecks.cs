using System.Net.Http.Headers;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace LocalRag.Web;

public sealed class SyncStateHealthCheck(IDbContextFactory<SyncStateDbContext> contextFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await dbContext.AdminSettings.AnyAsync(cancellationToken).ConfigureAwait(false);
        return HealthCheckResult.Healthy();
    }
}

public sealed class QdrantHealthCheck(IVectorStore vectorStore) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var isHealthy = await vectorStore.CheckHealthAsync(cancellationToken).ConfigureAwait(false);
        return isHealthy
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("The configured Qdrant collection is unavailable.");
    }
}

public sealed class LlmEndpointHealthCheck(
    IHttpClientFactory httpClientFactory,
    IOptions<LlmProviderOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var providerOptions = options.Value;
        var endpoint = new Uri(LlmProviderOptions.NormalizeEndpoint(providerOptions.ProviderKind, providerOptions.ChatEndpoint));
        var endpointBuilder = new UriBuilder(endpoint)
        {
            Path = $"{endpoint.AbsolutePath.TrimEnd('/')}/models",
            Query = string.Empty,
            Fragment = string.Empty,
        };
        using var request = new HttpRequestMessage(HttpMethod.Get, endpointBuilder.Uri);
        var apiKey = string.IsNullOrWhiteSpace(providerOptions.ChatApiKey) ? "ollama" : providerOptions.ChatApiKey;
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

        using var client = httpClientFactory.CreateClient("LlmHealth");
        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);

        return response.IsSuccessStatusCode
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy($"The LLM models endpoint returned HTTP {(int)response.StatusCode}.");
    }
}

public sealed class SqlServerHealthCheck(ISqlConnectionStringProvider connectionStrings) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var connectionString = await connectionStrings.GetConnectionStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return HealthCheckResult.Healthy("SQL Server is not configured; SQL tools are disabled.");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return HealthCheckResult.Healthy();
    }
}
