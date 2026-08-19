using System.Text;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class CsvDocumentParserTests
{
    [Fact]
    public async Task ExtractTextAsync_RendersRecordsAsMarkdownTable()
    {
        var parser = new CsvDocumentParser();
        var csv = "Name,Age\nAlice,30\nBob,25\n";
        var bytes = Encoding.UTF8.GetBytes(csv);

        var text = await parser.ExtractTextAsync(bytes);

        Assert.Contains("| Name | Age |", text);
        Assert.Contains("| --- | --- |", text);
        Assert.Contains("| Alice | 30 |", text);
        Assert.Contains("| Bob | 25 |", text);
    }
}
