using System.Globalization;
using System.Text.RegularExpressions;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;

namespace LocalRag.Ingestion.Worker;

/// <summary>Builds human-readable citation labels from a source mapping and a row key.</summary>
public static class IngestionLabeling
{
    private const int MaximumRecordHeaderCharacters = 2048;
    private static readonly Regex TemplatePlaceholder = new(@"\{(?<name>[^{}]+)\}", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string BuildLabel(IngestionSourceMapping mapping, string key) =>
        RenderTemplate(mapping.CitationLabelTemplate, mapping, key, null, null);

    public static string BuildLabel(
        IngestionSourceMapping mapping,
        string key,
        IReadOnlyDictionary<string, string?> record) =>
        RenderTemplate(mapping.CitationLabelTemplate, mapping, key,
            mapping.RecordFileColumns.Count > 0 ? "" : null, record);

    /// <summary>File-link mappings: also resolves <c>{FileName}</c> to the downloaded file's name.</summary>
    public static string BuildLabel(IngestionSourceMapping mapping, string key, string fileName) =>
        RenderTemplate(mapping.CitationLabelTemplate, mapping, key, fileName, null);

    public static string BuildLabel(
        IngestionSourceMapping mapping, string key, string fileName, IReadOnlyDictionary<string, string?> record) =>
        RenderTemplate(mapping.CitationLabelTemplate, mapping, key, fileName, record);

    public static string? BuildRecordHeader(
        IngestionSourceMapping mapping,
        string key,
        IReadOnlyDictionary<string, string?> record)
    {
        if (string.IsNullOrWhiteSpace(mapping.RecordHeaderTemplate))
        {
            return null;
        }

        var header = RenderTemplate(mapping.RecordHeaderTemplate, mapping, key, null, record);
        if (header.Length > MaximumRecordHeaderCharacters)
        {
            throw new InvalidDataException(
                $"The rendered record header exceeds {MaximumRecordHeaderCharacters} characters.");
        }

        return header;
    }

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

    private static string RenderTemplate(
        string template,
        IngestionSourceMapping mapping,
        string key,
        string? fileName,
        IReadOnlyDictionary<string, string?>? record) =>
        TemplatePlaceholder.Replace(template, match =>
        {
            var name = match.Groups["name"].Value;
            if (string.Equals(name, "TableName", StringComparison.Ordinal))
            {
                return mapping.TableName;
            }

            if (string.Equals(name, "KeyValue", StringComparison.Ordinal))
            {
                return key;
            }

            if (string.Equals(name, "FileName", StringComparison.Ordinal) && fileName is not null)
            {
                return fileName;
            }

            if (record is not null)
            {
                foreach (var field in record)
                {
                    if (string.Equals(field.Key, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return field.Value ?? string.Empty;
                    }
                }
            }

            throw new InvalidOperationException($"Template placeholder '{{{name}}}' has no mapped value.");
        });
}
