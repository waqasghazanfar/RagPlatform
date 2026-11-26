using System.Text;
using ClosedXML.Excel;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Extracts text from Excel workbooks (.xlsx) using ClosedXML. Each worksheet
/// is rendered as a Markdown table (sheet name as heading, first used row as
/// header, remaining rows as pipe-delimited data rows) for retrieval quality.
/// </summary>
public sealed class ExcelDocumentParser : IDocumentParser
{
    public async Task<string> ExtractTextAsync(byte[] content, CancellationToken cancellationToken = default) =>
        string.Concat((await ExtractSectionsAsync(content, cancellationToken).ConfigureAwait(false)).Select(section => section.Text));

    /// <summary>Returns one section per worksheet that has a used range, named after the sheet.</summary>
    public Task<IReadOnlyList<DocumentSection>> ExtractSectionsAsync(byte[] content, CancellationToken cancellationToken = default)
    {
        var sections = new List<DocumentSection>();

        using var stream = new MemoryStream(content);
        using var workbook = new XLWorkbook(stream);

        foreach (var worksheet in workbook.Worksheets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var range = worksheet.RangeUsed();
            if (range is null)
            {
                continue;
            }

            var text = new StringBuilder();
            text.AppendLine($"## {worksheet.Name}");
            text.AppendLine();

            var rows = range.RowsUsed().ToList();
            if (rows.Count > 0)
            {
                var headerCells = rows[0].Cells(range.FirstColumn().ColumnNumber(), range.LastColumn().ColumnNumber()).ToList();
                AppendMarkdownRow(text, headerCells.Select(c => c.GetFormattedString()));
                AppendMarkdownSeparator(text, headerCells.Count);

                foreach (var row in rows.Skip(1))
                {
                    var cells = row.Cells(range.FirstColumn().ColumnNumber(), range.LastColumn().ColumnNumber());
                    AppendMarkdownRow(text, cells.Select(c => c.GetFormattedString()));
                }

                text.AppendLine();
            }

            sections.Add(new DocumentSection(text.ToString(), SheetName: worksheet.Name));
        }

        return Task.FromResult<IReadOnlyList<DocumentSection>>(sections);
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
