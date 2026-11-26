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

    [Fact]
    public async Task ExtractSectionsAsync_ReturnsOneNamedSectionPerUsedSheet()
    {
        using var workbook = new XLWorkbook();
        workbook.Worksheets.Add("Q1").Cell(1, 1).Value = "Revenue";
        workbook.Worksheets.Add("Empty");
        workbook.Worksheets.Add("Q2").Cell(1, 1).Value = "Costs";
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);

        var sections = await new ExcelDocumentParser().ExtractSectionsAsync(stream.ToArray());

        Assert.Equal(new[] { "Q1", "Q2" }, sections.Select(section => section.SheetName));
        Assert.Contains("Revenue", sections[0].Text);
        Assert.Contains("Costs", sections[1].Text);
        Assert.All(sections, section => Assert.Null(section.PageNumber));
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
