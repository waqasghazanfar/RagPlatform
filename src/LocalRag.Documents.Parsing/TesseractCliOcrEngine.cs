using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace LocalRag.Documents.Parsing;

/// <summary>Runs native Tesseract on Unix, where the managed package has no native libraries.</summary>
public sealed class TesseractCliOcrEngine(string tessDataPath, string executable = "tesseract") : IOcrEngine
{
    private const int MaxOutputCharacters = 16 * 1024 * 1024;
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public async Task<OcrResult> ExtractTextAsync(byte[] imageBytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var argument in new[] { "stdin", "stdout", "-l", "eng", "--tessdata-dir", tessDataPath, "-c", "tessedit_create_tsv=1" })
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Tesseract.");
        using var registration = timeout.Token.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) { }
        });
        var outputTask = ReadBoundedAsync(process.StandardOutput, timeout);
        var errorTask = ReadBoundedAsync(process.StandardError, timeout);
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(imageBytes, timeout.Token).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await outputTask.ConfigureAwait(false);
            var error = await errorTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"Tesseract failed (exit code {process.ExitCode}): {error}");

            return ParseTsv(output);
        }
        finally
        {
            timeout.Cancel();
        }
    }

    private static async Task<string> ReadBoundedAsync(StreamReader reader, CancellationTokenSource cancellation)
    {
        var buffer = new char[4096];
        var result = new StringBuilder();
        int count;
        while ((count = await reader.ReadAsync(buffer.AsMemory(), cancellation.Token).ConfigureAwait(false)) > 0)
        {
            if (result.Length + count > MaxOutputCharacters)
            {
                cancellation.Cancel();
                throw new InvalidOperationException("Tesseract output exceeded the permitted size.");
            }
            result.Append(buffer, 0, count);
        }
        return result.ToString();
    }

    private static OcrResult ParseTsv(string tsv)
    {
        var text = new StringBuilder();
        string? previousLine = null;
        double confidence = 0;
        var words = 0;
        using var reader = new StringReader(tsv);
        while (reader.ReadLine() is { } line)
        {
            var fields = line.Split('\t', 12);
            if (fields.Length != 12 || fields[0] != "5" || string.IsNullOrWhiteSpace(fields[11]))
                continue;

            var lineId = string.Join(':', fields[1], fields[2], fields[3], fields[4]);
            if (text.Length > 0)
                text.Append(lineId == previousLine ? ' ' : '\n');
            text.Append(fields[11]);
            previousLine = lineId;
            if (double.TryParse(fields[10], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= 0)
            {
                confidence += value;
                words++;
            }
        }
        return new OcrResult(text.ToString(), words == 0 ? 0 : (float)(confidence / words / 100));
    }
}
