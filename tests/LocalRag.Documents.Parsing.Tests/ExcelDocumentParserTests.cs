using ClosedXML.Excel;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class ExcelDocumentParserTests
{
    [Fact]
    public async Task ExtractTextAsync_RendersWorksheetAsMarkdownTable()
    {
        var parser = new ExcelDocumentParser();
        var bytes = CreateWorkbook();

        var text = await parser.ExtractTextAsync(bytes);

        Assert.Contains("## Sheet1", text);
        Assert.Contains("| Name | Age |", text);
        Assert.Contains("| --- | --- |", text);
        Assert.Contains("| Alice | 30 |", text);
        Assert.Contains("| Bob | 25 |", text);
    }

    private static byte[] CreateWorkbook()
    {
        using var workbook = new XLWorkbook();
        var worksheet = workbook.Worksheets.Add("Sheet1");

        worksheet.Cell(1, 1).Value = "Name";
        worksheet.Cell(1, 2).Value = "Age";
        worksheet.Cell(2, 1).Value = "Alice";
        worksheet.Cell(2, 2).Value = 30;
        worksheet.Cell(3, 1).Value = "Bob";
        worksheet.Cell(3, 2).Value = 25;

        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }
}
