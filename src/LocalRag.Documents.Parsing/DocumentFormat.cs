namespace LocalRag.Documents.Parsing;

/// <summary>
/// Document format identified from the content bytes (magic numbers and
/// container structure), independent of the configured content kind.
/// </summary>
public enum DocumentFormat
{
    Unsupported = 0,
    Pdf,
    Docx,
    Xlsx,
    Pptx,
    Odf,
    Ole2,
    Rtf,
    Png,
    Jpeg,
    Tiff,
    Bmp,
    Gif,
    Html,
    Text,
}
