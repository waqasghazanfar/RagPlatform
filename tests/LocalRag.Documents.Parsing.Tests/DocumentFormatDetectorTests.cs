using System.IO.Compression;
using System.Text;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class DocumentFormatDetectorTests
{
    public static TheoryData<byte[], DocumentFormat> MagicByteCases => new()
    {
        { Encoding.ASCII.GetBytes("%PDF-1.7\n..."), DocumentFormat.Pdf },
        { new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00 }, DocumentFormat.Ole2 },
        { Encoding.ASCII.GetBytes("{\\rtf1\\ansi hello}"), DocumentFormat.Rtf },
        { new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 }, DocumentFormat.Png },
        { new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00 }, DocumentFormat.Jpeg },
        { new byte[] { (byte)'I', (byte)'I', 0x2A, 0x00, 0x08 }, DocumentFormat.Tiff },
        { new byte[] { (byte)'M', (byte)'M', 0x00, 0x2A, 0x08 }, DocumentFormat.Tiff },
        { Encoding.ASCII.GetBytes("GIF89a......"), DocumentFormat.Gif },
        { Encoding.ASCII.GetBytes("BM00000000000000"), DocumentFormat.Bmp },
    };

    [Theory]
    [MemberData(nameof(MagicByteCases))]
    public void Detect_RecognisesMagicBytes(byte[] content, DocumentFormat expected)
    {
        Assert.Equal(expected, DocumentFormatDetector.Detect(content));
    }

    [Theory]
    [InlineData("word/document.xml", DocumentFormat.Docx)]
    [InlineData("xl/workbook.xml", DocumentFormat.Xlsx)]
    [InlineData("xl/workbook.bin", DocumentFormat.Xlsx)]
    [InlineData("ppt/presentation.xml", DocumentFormat.Pptx)]
    [InlineData("mimetype", DocumentFormat.Odf)]
    [InlineData("random.txt", DocumentFormat.Unsupported)]
    public void Detect_InspectsZipEntries(string entryName, DocumentFormat expected)
    {
        var content = CreateZip("[Content_Types].xml", entryName);

        Assert.Equal(expected, DocumentFormatDetector.Detect(content));
    }

    [Fact]
    public void Detect_ReturnsUnsupported_ForCorruptZip()
    {
        var content = new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x01, 0x02, 0x03 };

        Assert.Equal(DocumentFormat.Unsupported, DocumentFormatDetector.Detect(content));
    }

    [Fact]
    public void Detect_ReturnsUnsupported_ForEmptyContent()
    {
        Assert.Equal(DocumentFormat.Unsupported, DocumentFormatDetector.Detect([]));
    }

    [Theory]
    [InlineData("id,name\n1,Alice\n")]
    [InlineData("مرحبا بالعالم")]
    [InlineData("plain text\twith tabs\r\n")]
    public void Detect_ReturnsText_ForUtf8Text(string text)
    {
        Assert.Equal(DocumentFormat.Text, DocumentFormatDetector.Detect(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void Detect_StripsUtf8Bom()
    {
        var content = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<html><body>x</body></html>")).ToArray();

        Assert.Equal(DocumentFormat.Html, DocumentFormatDetector.Detect(content));
    }

    [Fact]
    public void Detect_ReturnsHtml_ForMarkupWithLeadingWhitespace()
    {
        Assert.Equal(DocumentFormat.Html, DocumentFormatDetector.Detect(Encoding.UTF8.GetBytes("  \n<!DOCTYPE html><html></html>")));
    }

    [Fact]
    public void Detect_ReturnsUnsupported_ForBinaryGarbage()
    {
        var content = new byte[] { 0x01, 0x02, 0x00, 0x7F, 0x80, 0x81, 0xFE };

        Assert.Equal(DocumentFormat.Unsupported, DocumentFormatDetector.Detect(content));
    }

    [Fact]
    public void Detect_ReturnsUnsupported_ForTextWithManyControlCharacters()
    {
        var content = Encoding.UTF8.GetBytes("abc\u0001\u0002\u0003def");

        Assert.Equal(DocumentFormat.Unsupported, DocumentFormatDetector.Detect(content));
    }

    [Fact]
    public void Detect_ToleratesMultiByteCharacterCutAtSampleBoundary()
    {
        // 8191 ASCII bytes followed by a 2-byte character straddles the 8 KB sample.
        var content = Encoding.UTF8.GetBytes(new string('a', 8191) + "é" + new string('b', 10));

        Assert.Equal(DocumentFormat.Text, DocumentFormatDetector.Detect(content));
    }

    internal static byte[] CreateZip(params string[] entryNames)
    {
        using var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in entryNames)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open());
                writer.Write("x");
            }
        }

        return stream.ToArray();
    }
}
