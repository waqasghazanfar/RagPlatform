using LocalRag.Documents.Parsing;

namespace LocalRag.Documents.Parsing.Tests;

/// <summary>
/// Provides a single shared <see cref="TesseractOcrEngine"/> instance for
/// tests, pointed at the "tessdata" folder copied into the test output
/// directory by the Tesseract.Data.English package.
/// </summary>
internal static class TestOcrEngine
{
    public static TesseractOcrEngine Instance { get; } =
        new(Path.Combine(AppContext.BaseDirectory, "tessdata"));
}
