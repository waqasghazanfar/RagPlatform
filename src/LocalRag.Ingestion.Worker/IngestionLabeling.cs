using System.Globalization;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>Builds human-readable citation labels from a source mapping and a row key.</summary>
public static class IngestionLabeling
{
    public static string BuildLabel(IngestionSourceMapping mapping, string key) =>
        mapping.CitationLabelTemplate
            .Replace("{TableName}", mapping.TableName)
            .Replace("{KeyValue}", key);

    /// <summary>File-link mappings: also resolves <c>{FileName}</c> to the downloaded file's name.</summary>
    public static string BuildLabel(IngestionSourceMapping mapping, string key, string fileName) =>
        BuildLabel(mapping, key).Replace("{FileName}", fileName);

    /// <summary>Appends the section's locator, for example <c>Contract 12, page 4 (OCR)</c> or <c>Prices, sheet 'Q1'</c>.</summary>
    public static string WithLocator(string label, DocumentSection section)
    {
        var located = section switch
        {
            { PageNumber: int page } => string.Create(CultureInfo.InvariantCulture, $"{label}, page {page}"),
            { SheetName: { Length: > 0 } sheet } => $"{label}, sheet '{sheet}'",
            _ => label,
        };

        return section.FromOcr ? $"{located} (OCR)" : located;
    }
}
