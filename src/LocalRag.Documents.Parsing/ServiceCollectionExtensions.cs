using Microsoft.Extensions.DependencyInjection;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// DI registration for document parsing. Registers the parsers, the resolver,
/// and a default <see cref="TextChunker"/>.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDocumentParsing(this IServiceCollection services)
    {
        services.AddSingleton<PdfDocumentParser>();
        services.AddSingleton<WordDocumentParser>();
        services.AddSingleton<HtmlDocumentParser>();
        services.AddSingleton<DocumentParserResolver>();
        services.AddSingleton(new TextChunker());

        return services;
    }
}
