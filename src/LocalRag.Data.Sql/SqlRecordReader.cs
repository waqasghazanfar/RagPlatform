using System.Text;
using System.Runtime.CompilerServices;
using System.Data.Common;
using Dapper;
using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace LocalRag.Data.Sql;

/// <summary>Reads selected scalar columns from one catalog-validated SQL Server record.</summary>
public interface ISqlRecordReader
{
    Task<IReadOnlyDictionary<string, string?>?> ReadAsync(
        string schema,
        string table,
        IReadOnlyDictionary<string, string> keyValues,
        IReadOnlyList<string> columns,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ScanKeylessAsync(
        string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default);

    Task ValidateFileColumnsAsync(
        string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default);
}

public sealed class SqlRecordReader(
    ISqlConnectionStringProvider connectionStrings,
    IOptions<SqlRepositoryOptions> options) : ISqlRecordReader
{
    public const int MaximumColumns = 1024;
    public const int MaximumColumnCharacters = 65536;
    public const int MaximumRecordCharacters = 1048576;

    private static readonly HashSet<string> ScalarTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "bigint", "int", "smallint", "tinyint", "bit", "decimal", "numeric", "money", "smallmoney",
        "float", "real", "date", "datetime", "datetime2", "datetimeoffset", "smalldatetime", "time",
        "uniqueidentifier", "char", "nchar", "varchar", "nvarchar", "text", "ntext", "xml",
        "binary", "varbinary", "image", "timestamp", "rowversion",
    };

    private static readonly HashSet<string> BinaryTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "binary", "varbinary", "image", "timestamp", "rowversion",
    };

    public static bool IsSupportedType(string dataType) => ScalarTypes.Contains(dataType);

    public static bool IsMetadataSupportedType(string dataType) =>
        IsSupportedType(dataType) && !BinaryTypes.Contains(dataType);

    public static bool IsFileLinkSupportedType(string dataType) =>
        dataType.Equals("char", StringComparison.OrdinalIgnoreCase) ||
        dataType.Equals("nchar", StringComparison.OrdinalIgnoreCase) ||
        dataType.Equals("varchar", StringComparison.OrdinalIgnoreCase) ||
        dataType.Equals("nvarchar", StringComparison.OrdinalIgnoreCase) ||
        dataType.Equals("text", StringComparison.OrdinalIgnoreCase) ||
        dataType.Equals("ntext", StringComparison.OrdinalIgnoreCase);

    public async Task ValidateFileColumnsAsync(
        string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(schema);
        ArgumentException.ThrowIfNullOrEmpty(table);
        ArgumentNullException.ThrowIfNull(columns);
        var connectionString = await connectionStrings.GetConnectionStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No SQL Server connection string is configured.");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var definitions = await GetDefinitionsAsync(connection, schema, table, cancellationToken).ConfigureAwait(false);
        ValidateColumns(definitions, columns);
        foreach (var column in columns)
        {
            if (!IsFileLinkSupportedType(definitions[column].DataType))
            {
                throw new NotSupportedException($"File link column '{column}' must have a SQL character type.");
            }
        }
    }

    public async Task<IReadOnlyDictionary<string, string?>?> ReadAsync(
        string schema,
        string table,
        IReadOnlyDictionary<string, string> keyValues,
        IReadOnlyList<string> columns,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(schema);
        ArgumentException.ThrowIfNullOrEmpty(table);
        ArgumentNullException.ThrowIfNull(keyValues);
        ArgumentNullException.ThrowIfNull(columns);
        if (keyValues.Count is < 1 or > 32 || columns.Count is < 1 or > MaximumColumns)
        {
            throw new ArgumentOutOfRangeException(nameof(columns), "Select 1 to 1024 columns and 1 to 32 key columns.");
        }

        if (columns.Distinct(StringComparer.Ordinal).Count() != columns.Count)
        {
            throw new ArgumentException("Selected columns must be unique.", nameof(columns));
        }

        var connectionString = await connectionStrings.GetConnectionStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No SQL Server connection string is configured.");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var definitions = await GetDefinitionsAsync(connection, schema, table, cancellationToken).ConfigureAwait(false);
        ValidateColumns(definitions, columns.Concat(keyValues.Keys));

        var select = new StringBuilder("SELECT TOP (2) ");
        select.Append(BuildSelection(definitions, columns));
        select.Append($" FROM {SqlIdentifier.QuoteCatalogPart(schema)}.{SqlIdentifier.QuoteCatalogPart(table)} WHERE ");
        var parameters = CreateLimits();
        var keyIndex = 0;
        foreach (var key in keyValues)
        {
            if (keyIndex > 0)
            {
                select.Append(" AND ");
            }

            select.Append($"{SqlIdentifier.QuoteCatalogPart(key.Key)} = @Key{keyIndex}");
            parameters.Add($"Key{keyIndex}", key.Value);
            keyIndex++;
        }

        var command = new CommandDefinition(
            select.ToString(),
            parameters,
            commandTimeout: options.Value.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        await using var reader = await connection.ExecuteReaderAsync(command).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var result = await ReadValuesAsync(reader, columns, cancellationToken).ConfigureAwait(false);
        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The selected key does not identify a unique source record.");
        }

        return result;
    }

    public async IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ScanKeylessAsync(
        string schema, string table, IReadOnlyList<string> columns,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(schema);
        ArgumentException.ThrowIfNullOrEmpty(table);
        ArgumentNullException.ThrowIfNull(columns);
        if (columns.Count is < 1 or > MaximumColumns || columns.Distinct(StringComparer.Ordinal).Count() != columns.Count)
        {
            throw new ArgumentException("Select 1 to 1024 distinct columns.", nameof(columns));
        }

        var connectionString = await connectionStrings.GetConnectionStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No SQL Server connection string is configured.");
        }

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var definitions = await GetDefinitionsAsync(connection, schema, table, cancellationToken).ConfigureAwait(false);
        ValidateColumns(definitions, columns);
        var command = new CommandDefinition(
            $"SELECT {BuildSelection(definitions, columns)} FROM {SqlIdentifier.QuoteCatalogPart(schema)}.{SqlIdentifier.QuoteCatalogPart(table)}",
            CreateLimits(), commandTimeout: options.Value.CommandTimeoutSeconds, cancellationToken: cancellationToken);
        await using var reader = await connection.ExecuteReaderAsync(command).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return await ReadValuesAsync(reader, columns, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Dictionary<string, ColumnDefinition>> GetDefinitionsAsync(
        SqlConnection connection, string schema, string table, CancellationToken cancellationToken)
    {
        var catalogCommand = new CommandDefinition(
            """
            SELECT c.name AS Name, TYPE_NAME(c.system_type_id) AS DataType
            FROM sys.objects AS o
            JOIN sys.schemas AS s ON s.schema_id = o.schema_id
            JOIN sys.columns AS c ON c.object_id = o.object_id
            WHERE s.name = @Schema AND o.name = @Table
                AND o.type IN ('U', 'V') AND o.is_ms_shipped = 0
            ORDER BY c.column_id
            """,
            new { Schema = schema, Table = table },
            commandTimeout: options.Value.CommandTimeoutSeconds,
            cancellationToken: cancellationToken);
        return (await connection.QueryAsync<ColumnDefinition>(catalogCommand).ConfigureAwait(false))
            .ToDictionary(column => column.Name, StringComparer.Ordinal);
    }

    private static void ValidateColumns(Dictionary<string, ColumnDefinition> definitions, IEnumerable<string> columns)
    {
        foreach (var column in columns)
        {
            if (!definitions.TryGetValue(column, out var definition))
            {
                throw new InvalidOperationException($"Column '{column}' was not found in the selected table's catalog.");
            }

            if (!IsSupportedType(definition.DataType))
            {
                throw new NotSupportedException($"Column '{column}' has unsupported SQL type '{definition.DataType}'.");
            }
        }

    }

    private static string BuildSelection(Dictionary<string, ColumnDefinition> definitions, IReadOnlyList<string> columns)
    {
        var select = new StringBuilder();
        for (var index = 0; index < columns.Count; index++)
        {
            if (index > 0)
            {
                select.Append(", ");
            }

            var column = columns[index];
            var quoted = SqlIdentifier.QuoteCatalogPart(column);
            var dataType = definitions[column].DataType;
            var expression = BinaryTypes.Contains(dataType)
                ? $"CONVERT(nvarchar(max), CONVERT(varchar(max), SUBSTRING({quoted}, 1, @MaxBinaryBytes), 2))"
                : dataType is "money" or "smallmoney" or "float" or "real"
                    ? $"CONVERT(nvarchar(max), {quoted}, 2)"
                    : dataType is "datetime" or "datetime2" or "datetimeoffset" or "smalldatetime"
                        ? $"CONVERT(nvarchar(max), {quoted}, 127)"
                        : $"CONVERT(nvarchar(max), {quoted})";
            select.Append($"LEFT({expression}, @MaxColumnLength) AS [c{index}]");
        }

        return select.ToString();
    }

    private static DynamicParameters CreateLimits()
    {
        var parameters = new DynamicParameters();
        parameters.Add("MaxColumnLength", MaximumColumnCharacters + 1);
        parameters.Add("MaxBinaryBytes", MaximumColumnCharacters / 2 + 1);
        return parameters;
    }

    private static async Task<IReadOnlyDictionary<string, string?>> ReadValuesAsync(
        DbDataReader reader, IReadOnlyList<string> columns, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, string?>(columns.Count, StringComparer.Ordinal);
        var totalCharacters = 0;
        for (var index = 0; index < columns.Count; index++)
        {
            var value = await reader.IsDBNullAsync(index, cancellationToken).ConfigureAwait(false)
                ? null
                : reader.GetString(index);
            if (value is not null)
            {
                if (value.Length > MaximumColumnCharacters)
                {
                    throw new InvalidDataException($"Column '{columns[index]}' exceeds the record ingestion size limit.");
                }

                totalCharacters += value.Length;
                if (totalCharacters > MaximumRecordCharacters)
                {
                    throw new InvalidDataException("The selected record exceeds the ingestion size limit.");
                }
            }

            result.Add(columns[index], value);
        }

        return result;
    }

    private sealed record ColumnDefinition(string Name, string DataType);
}
