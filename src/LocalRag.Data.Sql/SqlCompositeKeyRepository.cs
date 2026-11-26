using Dapper;
using LocalRag.Shared;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

namespace LocalRag.Data.Sql;

public interface ISqlCompositeKeyRepository
{
    Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
        IngestionSourceMapping mapping, int pageSize, string? after, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
        IngestionSourceMapping mapping, long lastVersion, long currentVersion, int pageSize,
        ChangedRow? after, CancellationToken cancellationToken = default);
}

public sealed class SqlCompositeKeyRepository(
    ISqlConnectionStringProvider connectionStrings,
    IOptions<SqlRepositoryOptions> options) : ISqlCompositeKeyRepository
{
    public async Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
        IngestionSourceMapping mapping, int pageSize, string? after, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenValidatedAsync(mapping, pageSize, cancellationToken).ConfigureAwait(false);
        var keys = mapping.RecordKeyColumns;
        var parameters = CreateParameters(pageSize, after, keys);
        var table = QualifiedTable(mapping);
        var order = string.Join(", ", keys.Select(SqlIdentifier.QuoteCatalogPart));
        var afterPredicate = after is null ? "" : $" WHERE {BuildAfterPredicate(keys, "")}";
        var command = new CommandDefinition(
            $"SELECT TOP (@PageSize) {SelectKeys(keys, "")} FROM {table}{afterPredicate} ORDER BY {order}",
            parameters, commandTimeout: options.Value.CommandTimeoutSeconds, cancellationToken: cancellationToken);
        await using var reader = await connection.ExecuteReaderAsync(command).ConfigureAwait(false);
        var results = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(ReadKey(reader, keys.Count));
        }

        return results;
    }

    public async Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
        IngestionSourceMapping mapping, long lastVersion, long currentVersion, int pageSize,
        ChangedRow? after, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenValidatedAsync(mapping, pageSize, cancellationToken).ConfigureAwait(false);
        var keys = mapping.RecordKeyColumns;
        var parameters = CreateParameters(pageSize, after?.Key, keys);
        parameters.Add("Version", lastVersion);
        parameters.Add("CurrentVersion", currentVersion);
        var afterPredicate = "";
        if (after is not null)
        {
            parameters.Add("AfterVersion", after.Version);
            afterPredicate = $" AND (CT.SYS_CHANGE_VERSION > @AfterVersion OR " +
                $"(CT.SYS_CHANGE_VERSION = @AfterVersion AND {BuildAfterPredicate(keys, "CT.")}))";
        }

        var order = string.Join(", ", keys.Select(key => "CT." + SqlIdentifier.QuoteCatalogPart(key)));
        var command = new CommandDefinition(
            $"SELECT TOP (@PageSize) {SelectKeys(keys, "CT.")}, CT.SYS_CHANGE_VERSION, CT.SYS_CHANGE_OPERATION " +
            $"FROM CHANGETABLE(CHANGES {QualifiedTable(mapping)}, @Version) AS CT " +
            $"WHERE CT.SYS_CHANGE_VERSION <= @CurrentVersion{afterPredicate} ORDER BY CT.SYS_CHANGE_VERSION, {order}",
            parameters, commandTimeout: options.Value.CommandTimeoutSeconds, cancellationToken: cancellationToken);
        await using var reader = await connection.ExecuteReaderAsync(command).ConfigureAwait(false);
        var results = new List<ChangedRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            results.Add(new ChangedRow(ReadKey(reader, keys.Count), reader.GetInt64(keys.Count), reader.GetString(keys.Count + 1)));
        }

        return results;
    }

    private async Task<SqlConnection> OpenValidatedAsync(
        IngestionSourceMapping mapping, int pageSize, CancellationToken cancellationToken)
    {
        if (pageSize is < 1 or > SqlRepositoryOptions.MaximumBlobBatchSize)
        {
            throw new ArgumentOutOfRangeException(nameof(pageSize));
        }

        _ = QualifiedTable(mapping);
        var (schema, table) = SqlIdentifier.SplitObjectName(mapping.TableName);
        if (!string.Equals(schema, mapping.SchemaName, StringComparison.Ordinal) ||
            !string.Equals(table, mapping.ObjectName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The selected SQL record table identity is inconsistent.");
        }
        if (mapping.RecordKeyColumns.Count is < 1 or > 32 ||
            mapping.RecordKeyColumns.Distinct(StringComparer.Ordinal).Count() != mapping.RecordKeyColumns.Count)
        {
            throw new InvalidOperationException("The selected composite primary key is invalid.");
        }

        var connectionString = await connectionStrings.GetConnectionStringAsync(cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("No SQL Server connection string is configured.");
        }

        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var actual = (await connection.QueryAsync<string>(new CommandDefinition(
                """
                SELECT c.name FROM sys.tables AS t
                JOIN sys.schemas AS s ON s.schema_id = t.schema_id
                JOIN sys.columns AS c ON c.object_id = t.object_id
                JOIN sys.indexes AS i ON i.object_id = t.object_id AND i.is_primary_key = 1
                JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id AND ic.column_id = c.column_id
                WHERE s.name = @Schema AND t.name = @Table AND t.is_ms_shipped = 0
                ORDER BY c.column_id
                """,
                new { Schema = mapping.SchemaName, Table = mapping.ObjectName },
                commandTimeout: options.Value.CommandTimeoutSeconds,
                cancellationToken: cancellationToken)).ConfigureAwait(false)).AsList();
            if (!actual.SequenceEqual(mapping.RecordKeyColumns, StringComparer.Ordinal))
            {
                throw new InvalidOperationException("The selected composite key no longer matches the table's primary key.");
            }

            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static string QualifiedTable(IngestionSourceMapping mapping)
    {
        if (string.IsNullOrEmpty(mapping.SchemaName) || string.IsNullOrEmpty(mapping.ObjectName))
        {
            throw new InvalidOperationException("The selected SQL record mapping has no schema or table name.");
        }

        return $"{SqlIdentifier.QuoteCatalogPart(mapping.SchemaName)}.{SqlIdentifier.QuoteCatalogPart(mapping.ObjectName)}";
    }

    private static DynamicParameters CreateParameters(int pageSize, string? after, IReadOnlyList<string> keys)
    {
        var parameters = new DynamicParameters();
        parameters.Add("PageSize", pageSize);
        if (after is not null)
        {
            var values = SqlCompositeKey.Decode(after, keys);
            for (var index = 0; index < keys.Count; index++)
            {
                parameters.Add($"Key{index}", values[keys[index]]);
            }
        }

        return parameters;
    }

    private static string SelectKeys(IReadOnlyList<string> keys, string prefix) =>
        string.Join(", ", keys.Select(key => $"CONVERT(nvarchar(1024), {prefix}{SqlIdentifier.QuoteCatalogPart(key)})"));

    private static string BuildAfterPredicate(IReadOnlyList<string> keys, string prefix)
    {
        var alternatives = new List<string>(keys.Count);
        for (var index = 0; index < keys.Count; index++)
        {
            var terms = new List<string>(index + 1);
            for (var previous = 0; previous < index; previous++)
            {
                terms.Add($"{prefix}{SqlIdentifier.QuoteCatalogPart(keys[previous])} = @Key{previous}");
            }

            terms.Add($"{prefix}{SqlIdentifier.QuoteCatalogPart(keys[index])} > @Key{index}");
            alternatives.Add("(" + string.Join(" AND ", terms) + ")");
        }

        return "(" + string.Join(" OR ", alternatives) + ")";
    }

    private static string ReadKey(System.Data.Common.DbDataReader reader, int count)
    {
        var values = new string[count];
        for (var index = 0; index < count; index++)
        {
            values[index] = reader.GetString(index);
        }

        return SqlCompositeKey.Encode(values);
    }
}
