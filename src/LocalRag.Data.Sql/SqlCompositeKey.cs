using System.Text.Json;

namespace LocalRag.Data.Sql;

/// <summary>Encodes SQL key components in the bounded ingestion state key.</summary>
public static class SqlCompositeKey
{
    public const int MaximumEncodedLength = 512;

    public static string Encode(IReadOnlyList<string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 1 || values.Count > 32 || values.Any(value => value is null))
        {
            throw new ArgumentException("An encoded key must have 1 to 32 non-null values.", nameof(values));
        }

        var result = JsonSerializer.Serialize(values);
        if (result.Length > MaximumEncodedLength)
        {
            throw new InvalidDataException("A composite key exceeds the 512-character ingestion state limit.");
        }

        return result;
    }

    public static IReadOnlyDictionary<string, string> Decode(string encoded, IReadOnlyList<string> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        if (encoded.Length > MaximumEncodedLength)
        {
            throw new InvalidDataException("A composite key exceeds the 512-character ingestion state limit.");
        }

        string[]? values;
        try
        {
            values = JsonSerializer.Deserialize<string[]>(encoded);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The composite ingestion key is invalid.", exception);
        }

        if (columns.Count < 1 || columns.Count > 32 || values is null ||
            values.Length != columns.Count || values.Any(value => value is null) ||
            columns.Distinct(StringComparer.Ordinal).Count() != columns.Count)
        {
            throw new InvalidDataException("The composite ingestion key does not match the selected primary key.");
        }

        return columns.Select((column, index) => (column, value: values[index]))
            .ToDictionary(pair => pair.column, pair => pair.value, StringComparer.Ordinal);
    }
}
