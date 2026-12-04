using LocalRag.Data.Sql;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker.Tests;

/// <summary>
/// The AdventureWorks2022 test database prepared by <c>scripts/005-start-adventureworks.ps1</c>, configured
/// like the application: <c>LOCALRAG_TEST_SQL_CONNECTION</c> (may omit the password) and optional
/// <c>LOCALRAG_TEST_SQL_PASSWORD_FILE</c>. <c>LOCALRAG_TEST_SQL_ADMIN_PASSWORD_FILE</c> (the sa password)
/// enables the tests that touch rows to produce change-tracking entries.
/// </summary>
internal static class AdventureWorksDatabase
{
    public const string ConnectionVariable = "LOCALRAG_TEST_SQL_CONNECTION";
    public const string PasswordFileVariable = "LOCALRAG_TEST_SQL_PASSWORD_FILE";
    public const string AdminPasswordFileVariable = "LOCALRAG_TEST_SQL_ADMIN_PASSWORD_FILE";

    public static async Task<SqlServerRepository> RequireRepositoryAsync()
    {
        var options = Options.Create(new SqlRepositoryOptions
        {
            ConnectionString = Environment.GetEnvironmentVariable(ConnectionVariable),
            PasswordFile = Environment.GetEnvironmentVariable(PasswordFileVariable),
        });
        var connectionString = string.IsNullOrWhiteSpace(options.Value.ConnectionString)
            ? null
            : new ConfiguredSqlConnectionStringProvider(options).ConnectionString;
        IntegrationGuard.Require(
            connectionString is not null && await CanConnectAsync(connectionString),
            $"AdventureWorks is not configured or reachable. Run scripts/005-start-adventureworks.ps1 and set {ConnectionVariable} " +
            $"(and {PasswordFileVariable}); scripts/011-run-adventureworks-tests.ps1 does both.");

        return new SqlServerRepository(options, new ConfiguredSqlConnectionStringProvider(options));
    }

    /// <summary>A sysadmin connection for producing changes, or null (the caller skips) when not configured.</summary>
    public static string? AdminConnectionString()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable);
        var passwordFile = Environment.GetEnvironmentVariable(AdminPasswordFileVariable);
        if (string.IsNullOrWhiteSpace(connectionString) || string.IsNullOrWhiteSpace(passwordFile) || !File.Exists(passwordFile))
        {
            return null;
        }

        return new SqlConnectionStringBuilder(connectionString)
        {
            UserID = "sa",
            Password = File.ReadAllText(passwordFile).TrimEnd('\r', '\n'),
        }.ConnectionString;
    }

    private static async Task<bool> CanConnectAsync(string connectionString)
    {
        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 5 };
            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            return true;
        }
        catch (SqlException)
        {
            return false;
        }
    }
}
