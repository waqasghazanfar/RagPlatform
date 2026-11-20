using Xunit;

namespace LocalRag.Data.VectorStore.Tests;

/// <summary>
/// Makes integration tests honest: when prerequisites (Qdrant, Ollama, models)
/// are missing the test is reported as Skipped rather than Passed, and when
/// <c>LOCALRAG_REQUIRE_INTEGRATION=1</c> (CI integration job, release gates) it fails.
/// </summary>
internal static class IntegrationGuard
{
    public const string Category = "Integration";
    public const string RequireVariable = "LOCALRAG_REQUIRE_INTEGRATION";

    public static void Require(bool available, string reason)
    {
        if (available)
        {
            return;
        }

        if (Environment.GetEnvironmentVariable(RequireVariable) == "1")
        {
            throw new InvalidOperationException($"Integration prerequisites missing and {RequireVariable}=1: {reason}");
        }

        Skip.If(true, reason);
    }
}
