using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace LocalRag.Data.Sql;

/// <summary>
/// Returns <see cref="SqlRepositoryOptions.ConnectionString"/> from configuration, adding the
/// password from <see cref="SqlRepositoryOptions.PasswordFile"/> when one is configured.
/// </summary>
public sealed class ConfiguredSqlConnectionStringProvider : ISqlConnectionStringProvider
{
    private readonly string? _connectionString;

    public ConfiguredSqlConnectionStringProvider(IOptions<SqlRepositoryOptions> options) =>
        _connectionString = Build(options.Value);

    /// <summary>The configured connection string, or <c>null</c> when none is configured.</summary>
    public string? ConnectionString => _connectionString;

    public Task<string?> GetConnectionStringAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_connectionString);

    private static string? Build(SqlRepositoryOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.ConnectionString))
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(options.PasswordFile))
        {
            return options.ConnectionString;
        }

        if (!File.Exists(options.PasswordFile))
        {
            throw new FileNotFoundException(
                $"The configured {SqlRepositoryOptions.SectionName}:PasswordFile does not exist.",
                options.PasswordFile);
        }

        return new SqlConnectionStringBuilder(options.ConnectionString)
        {
            Password = File.ReadAllText(options.PasswordFile).TrimEnd('\r', '\n'),
        }.ConnectionString;
    }
}
