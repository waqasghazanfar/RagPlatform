using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// DI registration for document parsing. Registers the parsers, the resolver,
/// the OCR engine, and a default <see cref="TextChunker"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDocumentParsing(this IServiceCollection services)
    {
        // The Tesseract.Data.English package copies eng.traineddata into a
        // "tessdata" folder alongside the built output, so the engine can
        // locate it relative to the running process's base directory.
        var tessDataPath = Path.Combine(AppContext.BaseDirectory, "tessdata");

        services.AddSingleton(new TesseractOcrEngine(tessDataPath));
        services.AddSingleton<PdfDocumentParser>();
        services.AddSingleton<WordDocumentParser>();
        services.AddSingleton<HtmlDocumentParser>();
        services.AddSingleton<ExcelDocumentParser>();
        services.AddSingleton<CsvDocumentParser>();
        services.AddSingleton<ImageDocumentParser>();
        services.AddSingleton<DocumentParserResolver>();
        services.AddSingleton(new TextChunker());

        return services;
    }
}
