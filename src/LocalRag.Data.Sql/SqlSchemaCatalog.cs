using Dapper;
using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace LocalRag.Data.Sql;

public sealed record SqlCatalogTable(int ObjectId, string SchemaName, string TableName, bool ChangeTrackingEnabled, bool IsView = false);

public sealed record SqlCatalogColumn(int ColumnId, string Name, string DataType, int MaxLength, bool IsNullable, bool IsPrimaryKey);

public sealed record SqlDatabaseIdentity(string ServerName, string DatabaseName);

public interface ISqlDatabaseIdentityProvider
{
    Task<SqlDatabaseIdentity> GetIdentityAsync(CancellationToken cancellationToken = default);
}

/// <summary>Read-only, paged access to the SQL Server catalog visible to the configured login.</summary>
public sealed class SqlSchemaCatalog(
    ISqlConnectionStringProvider connectionStrings,
    IOptions<SqlRepositoryOptions> options) : ISqlDatabaseIdentityProvider
{
    public const int PageSize = 100;

    public static string QuoteIngestionIdentifier(string name) => SqlIdentifier.QuoteCatalogPart(name);

    public static bool IsUsablePrimaryKey(IReadOnlyList<SqlCatalogColumn> keys, out bool encodeKey)
    {
        string[] keyTypes = ["int", "bigint", "smallint", "tinyint", "uniqueidentifier", "char", "nchar", "varchar", "nvarchar"];
        encodeKey = keys.Count > 1 || (keys.Count == 1 &&
            keys[0].DataType is "char" or "nchar" or "varchar" or "nvarchar");
        if (keys.Count is 0 or > 32 || keys.Any(key =>
            !keyTypes.Contains(key.DataType, StringComparer.OrdinalIgnoreCase) ||
            (key.DataType is "nvarchar" or "nchar" ? key.MaxLength / 2 : key.MaxLength) > 512))
        {
            return false;
        }

        if (!encodeKey)
        {
            return true;
        }

        var maximumEncodedLength = 2 + keys.Count - 1 + keys.Sum(key =>
            2 + (key.DataType.ToLowerInvariant() switch
            {
                "bigint" => 20,
                "int" => 11,
                "smallint" => 6,
                "tinyint" => 3,
                "uniqueidentifier" => 36,
                "nvarchar" or "nchar" => key.MaxLength / 2 * 6,
                _ => key.MaxLength * 6,
            }));
        return maximumEncodedLength <= SqlCompositeKey.MaximumEncodedLength;
    }

    public static async Task TestConnectionAsync(string connectionString, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<SqlDatabaseIdentity> GetIdentityAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await connection.QuerySingleAsync<SqlDatabaseIdentity>(new CommandDefinition(
            "SELECT CONVERT(nvarchar(128), SERVERPROPERTY('ServerName')) AS ServerName, DB_NAME() AS DatabaseName",
            commandTimeout: options.Value.CommandTimeoutSeconds,
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<SqlCatalogTable>> GetTablesAsync(
        int? afterObjectId = null,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(
            """
            SELECT TOP (@PageSize) o.object_id AS ObjectId, s.name AS SchemaName, o.name AS TableName,
                CAST(CASE WHEN ct.object_id IS NULL THEN 0 ELSE 1 END AS bit) AS ChangeTrackingEnabled,
                CAST(CASE WHEN o.type = 'V' THEN 1 ELSE 0 END AS bit) AS IsView
            FROM sys.objects AS o
            JOIN sys.schemas AS s ON s.schema_id = o.schema_id
            LEFT JOIN sys.change_tracking_tables AS ct ON ct.object_id = o.object_id AND o.type = 'U'
            WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0
                AND (@AfterObjectId IS NULL OR o.object_id > @AfterObjectId)
            ORDER BY o.object_id
            """,
            new { PageSize = PageSize + 1, AfterObjectId = afterObjectId },
            commandTimeout: options.Value.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return (await connection.QueryAsync<SqlCatalogTable>(command).ConfigureAwait(false)).AsList();
    }

    public async Task<IReadOnlyList<SqlCatalogColumn>> GetColumnsAsync(
        int objectId,
        int afterColumnId = 0,
        CancellationToken cancellationToken = default)
    {
        await using var connection = await CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
        var command = new CommandDefinition(
            """
            SELECT TOP (@PageSize) c.column_id AS ColumnId, c.name AS Name, TYPE_NAME(c.system_type_id) AS DataType,
                CAST(c.max_length AS int) AS MaxLength,
                c.is_nullable AS IsNullable,
                CAST(CASE WHEN EXISTS (
                    SELECT 1 FROM sys.indexes AS i
                    JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                    WHERE i.object_id = c.object_id AND i.is_primary_key = 1 AND ic.column_id = c.column_id
                ) THEN 1 ELSE 0 END AS bit) AS IsPrimaryKey
            FROM sys.columns AS c
            JOIN sys.objects AS o ON o.object_id = c.object_id
                AND o.type IN ('U', 'V') AND o.is_ms_shipped = 0
            WHERE c.object_id = @ObjectId AND c.column_id > @AfterColumnId
            ORDER BY c.column_id
            """,
            new { PageSize = PageSize + 1, ObjectId = objectId, AfterColumnId = afterColumnId },
            commandTimeout: options.Value.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return (await connection.QueryAsync<SqlCatalogColumn>(command).ConfigureAwait(false)).AsList();
    }

    private async Task<SqlConnection> CreateConnectionAsync(CancellationToken cancellationToken)
    {
        var connectionString = await connectionStrings.GetConnectionStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No SQL Server connection string is configured.");
        }

        return new SqlConnection(connectionString);
    }
}
