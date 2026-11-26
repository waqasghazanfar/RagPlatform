namespace LocalRag.Documents.Parsing;

/// <summary>
/// A part of a document that chunks never cross, with the locator its citations show:
/// a PDF page, an Excel sheet, and whether the text came from OCR.
/// </summary>
public sealed record DocumentSection(string Text, int? PageNumber = null, string? SheetName = null, bool FromOcr = false);
