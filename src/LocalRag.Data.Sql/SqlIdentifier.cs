using System.Text.RegularExpressions;
using System.Text;

namespace LocalRag.Data.Sql;

/// <summary>
/// Validates and bracket-quotes a SQL identifier (table/column name) to prevent
/// SQL injection when building dynamic queries from configured source mappings.
/// </summary>
internal static class SqlIdentifier
{
    private static readonly Regex Valid = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static bool IsValidIdentifier(string identifier) =>
        !string.IsNullOrWhiteSpace(identifier) && Valid.IsMatch(identifier);

    /// <summary>Quotes a single-part name such as a column.</summary>
    public static string Quote(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("SQL identifier must not be empty.", nameof(identifier));
        }

        if (identifier[0] == '[')
        {
            var offset = 0;
            var parsed = ReadQuotedPart(identifier, ref offset);
            if (offset != identifier.Length)
            {
                throw new ArgumentException("Invalid quoted SQL identifier.", nameof(identifier));
            }

            return QuoteCatalogPart(parsed);
        }

        if (!IsValidIdentifier(identifier))
        {
            throw new ArgumentException($"Invalid SQL identifier: '{identifier}'.", nameof(identifier));
        }

        return "[" + identifier + "]";
    }

    /// <summary>Quotes a table or view name given as <c>Name</c> or <c>Schema.Name</c>.</summary>
    public static string QuoteObject(string objectName)
    {
        if (!string.IsNullOrEmpty(objectName) && objectName[0] == '[')
        {
            var (quotedSchema, quotedName) = SplitObjectName(objectName);
            return quotedSchema is null
                ? QuoteCatalogPart(quotedName)
                : QuoteCatalogPart(quotedSchema) + "." + QuoteCatalogPart(quotedName);
        }

        var (schema, name) = SplitObjectName(objectName);
        return schema is null ? Quote(name) : Quote(schema) + "." + Quote(name);
    }

    /// <summary>Splits <c>Schema.Name</c> into its parts; the schema is null for a one-part name.</summary>
    public static (string? Schema, string Name) SplitObjectName(string objectName)
    {
        if (string.IsNullOrWhiteSpace(objectName))
        {
            throw new ArgumentException("SQL object name must not be empty.", nameof(objectName));
        }

        if (objectName[0] == '[')
        {
            var offset = 0;
            var first = ReadQuotedPart(objectName, ref offset);
            if (offset == objectName.Length)
            {
                return (null, first);
            }

            if (objectName[offset++] != '.')
            {
                throw new ArgumentException("Invalid quoted SQL object name.", nameof(objectName));
            }

            var second = ReadQuotedPart(objectName, ref offset);
            if (offset != objectName.Length)
            {
                throw new ArgumentException("Invalid quoted SQL object name.", nameof(objectName));
            }

            return (first, second);
        }

        var parts = objectName.Split('.');
        return parts.Length switch
        {
            1 => (null, parts[0]),
            2 => (parts[0], parts[1]),
            _ => throw new ArgumentException($"Invalid SQL object name: '{objectName}'. Use 'Name' or 'Schema.Name'.", nameof(objectName)),
        };
    }

    public static string QuoteCatalogPart(string name)
    {
        if (name.Length is < 1 or > 128 || name.Contains('\0'))
        {
            throw new ArgumentException("Invalid SQL catalog identifier.", nameof(name));
        }

        return "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
    }

    private static string ReadQuotedPart(string value, ref int offset)
    {
        if (offset >= value.Length || value[offset++] != '[')
        {
            throw new ArgumentException("Invalid quoted SQL identifier.", nameof(value));
        }

        var result = new StringBuilder();
        while (offset < value.Length)
        {
            var character = value[offset++];
            if (character != ']')
            {
                result.Append(character);
                continue;
            }

            if (offset < value.Length && value[offset] == ']')
            {
                result.Append(']');
                offset++;
                continue;
            }

            var name = result.ToString();
            _ = QuoteCatalogPart(name);
            return name;
        }

        throw new ArgumentException("Unterminated quoted SQL identifier.", nameof(value));
    }
}
