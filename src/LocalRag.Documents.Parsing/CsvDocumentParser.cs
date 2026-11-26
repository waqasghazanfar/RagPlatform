using System.Text;
using CsvHelper;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Extracts text from CSV files using CsvHelper. Output is rendered as a
/// Markdown table (first row as header, remaining rows as pipe-delimited data
/// rows), matching <see cref="ExcelDocumentParser"/>'s format for consistency.
/// </summary>
public sealed class CsvDocumentParser : IDocumentParser
{
    public Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var text = new StringBuilder();

        using var stream = new MemoryStream(content);
        using var reader = new StreamReader(stream);
        using var csv = CsvReader.Create(
            reader,
            CsvReaderOptions.Default with { Separator = ',', HasHeader = false });

        var isHeaderRow = true;
        var columnCount = 0;

        while (csv.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (csv.FieldCount == 0)
            {
                continue;
            }

            var row = Enumerable.Range(0, csv.FieldCount)
                .Select(csv.GetString)
                .ToArray();

            AppendMarkdownRow(text, row);

            if (isHeaderRow)
            {
                columnCount = row.Length;
                AppendMarkdownSeparator(text, columnCount);
                isHeaderRow = false;
            }
        }

        return Task.FromResult(text.ToString());
    }

    private static void AppendMarkdownRow(StringBuilder text, IEnumerable<string> cellValues)
    {
        text.Append("| ");
        text.Append(string.Join(" | ", cellValues.Select(v => v.Replace('|', '/'))));
        text.AppendLine(" |");
    }

    private static void AppendMarkdownSeparator(StringBuilder text, int columnCount)
    {
        text.Append('|');
        for (var i = 0; i < columnCount; i++)
        {
            text.Append(" --- |");
        }

        text.AppendLine();
    }
}
