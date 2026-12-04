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
        // The executable host must reference Tesseract.Data.English so its
        // build output contains eng.traineddata in the "tessdata" folder.
        var tessDataPath = Path.Combine(AppContext.BaseDirectory, "tessdata");

        if (OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())
        {
            services.AddSingleton<IOcrEngine>(_ => new TesseractCliOcrEngine(tessDataPath));
        }
        else
        {
            services.AddSingleton<TesseractOcrEngine>(_ => new TesseractOcrEngine(tessDataPath));
            services.AddSingleton<IOcrEngine>(serviceProvider => serviceProvider.GetRequiredService<TesseractOcrEngine>());
        }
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
