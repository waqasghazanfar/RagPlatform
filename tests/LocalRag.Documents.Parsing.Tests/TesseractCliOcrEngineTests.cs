using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class TesseractCliOcrEngineTests
{
    [Fact]
    public void AddDocumentParsing_UsesNativeTesseractOnUnix()
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux()) return;

        using var services = new ServiceCollection().AddDocumentParsing().BuildServiceProvider();
        Assert.IsType<TesseractCliOcrEngine>(services.GetRequiredService<IOcrEngine>());
    }

    [Fact]
    public async Task ExtractTextAsync_DoesNotStartProcessWhenCancelled()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new TesseractCliOcrEngine("test-data", "nonexistent-tesseract").ExtractTextAsync([1], cancellation.Token));
    }

    [Fact]
    public async Task ExtractTextAsync_ParsesWordsAndConfidenceFromTsv()
    {
        if (OperatingSystem.IsWindows()) return;

        var path = Path.Combine(Path.GetTempPath(), $"localrag-ocr-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllTextAsync(path, """
                #!/bin/sh
                [ "$7" = "-c" ] && [ "$8" = "tessedit_create_tsv=1" ] || exit 5
                cat >/dev/null
                printf 'level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n'
                printf '5\t1\t1\t1\t1\t1\t0\t0\t1\t1\t80\tHello\n'
                printf '5\t1\t1\t1\t1\t2\t0\t0\t1\t1\t90\tworld\n'
                printf '5\t1\t1\t1\t2\t1\t0\t0\t1\t1\t70\tNext\n'
                """);
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var result = await new TesseractCliOcrEngine("test-data", path).ExtractTextAsync([1, 2, 3]);

            Assert.Equal("Hello world\nNext", result.Text);
            Assert.Equal(0.8f, result.Confidence, 3);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ExtractTextAsync_ReportsTesseractFailure()
    {
        if (OperatingSystem.IsWindows()) return;

        var path = Path.Combine(Path.GetTempPath(), $"localrag-ocr-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllTextAsync(path, "#!/bin/sh\ncat >/dev/null\necho 'invalid image' >&2\nexit 2\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new TesseractCliOcrEngine("test-data", path).ExtractTextAsync([1]));
            Assert.Contains("exit code 2", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
