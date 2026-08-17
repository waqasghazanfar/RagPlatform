using System.Text.RegularExpressions;

namespace LocalRag.Data.Sql;

/// <summary>
/// Validates and bracket-quotes a SQL identifier (table/column name) to prevent
/// SQL injection when building dynamic queries from configured source mappings.
/// </summary>
internal static class SqlIdentifier
{
    private static readonly Regex Valid = new(@"^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

    public static string Quote(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("SQL identifier must not be empty.", nameof(identifier));
        }

        if (!Valid.IsMatch(identifier))
        {
            throw new ArgumentException($"Invalid SQL identifier: '{identifier}'.", nameof(identifier));
        }

        return "[" + identifier + "]";
    }
}
