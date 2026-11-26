using System.Security.Cryptography;
using System.Text.Json;

namespace LocalRag.Shared;

public static class IngestionSourceIdentity
{
    public static string GetScope(IngestionSourceMapping mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);

        var identity = JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            mapping.TableName,
            mapping.KeyColumn,
            mapping.SourceColumn,
            mapping.ContentKind.ToString(),
        });

        return $"mapping:{Convert.ToHexString(SHA256.HashData(identity))}";
    }
}
