using Tesseract;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Result of an OCR pass over a single image: the extracted text and
/// Tesseract's mean confidence for the page (0.0-1.0). Confidence is not
/// currently used for routing decisions, but is captured so a future
/// confidence-based escalation (e.g., to a vision-capable LLM for low-quality
/// pages) can be added without reworking this contract.
/// </summary>
public sealed record OcrResult(string Text, float Confidence);

/// <summary>
/// Wraps a single, English-only Tesseract OCR engine instance. Ingestion runs
/// single-threaded/sequentially today, so one long-lived engine is
/// sufficient; revisit (pooling, per-call instances, or locking) if ingestion
/// ever becomes concurrent, since <see cref="TesseractEngine"/> is not
/// thread-safe.
/// </summary>
public sealed class TesseractOcrEngine : IOcrEngine, IDisposable
{
    private readonly TesseractEngine _engine;

    public TesseractOcrEngine(string tessDataPath)
    {
        _engine = new TesseractEngine(tessDataPath, "eng", EngineMode.Default);
    }

    public Task<OcrResult> ExtractTextAsync(byte[] imageBytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var pix = Pix.LoadFromMemory(imageBytes);
        using var page = _engine.Process(pix);

        var text = page.GetText();
        var confidence = page.GetMeanConfidence();

        return Task.FromResult(new OcrResult(text, confidence));
    }

    public void Dispose() => _engine.Dispose();
}
