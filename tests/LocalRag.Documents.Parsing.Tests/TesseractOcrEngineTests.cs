using SkiaSharp;
using Xunit;

namespace LocalRag.Documents.Parsing.Tests;

public class TesseractOcrEngineTests
{
    [Fact]
    public async Task ExtractTextAsync_ReturnsExpectedText_ForSyntheticPrintedImage()
    {
        var imageBytes = CreateTextImage("HELLO WORLD");

        var result = await TestOcrEngine.Instance.ExtractTextAsync(imageBytes);

        Assert.Contains("HELLO", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WORLD", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Renders plain black text on a white background using SkiaSharp, since
    /// Tesseract is deterministic and CPU-only (no skip-logic needed, unlike
    /// the Qdrant integration tests which require an external service).
    /// </summary>
    internal static byte[] CreateTextImage(string text)
    {
        using var bitmap = new SKBitmap(600, 150);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);

        using var font = new SKFont(SKTypeface.Default, size: 48);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };

        canvas.DrawText(text, 20, 90, SKTextAlign.Left, font, paint);
        canvas.Flush();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, quality: 100);

        return data.ToArray();
    }
}
