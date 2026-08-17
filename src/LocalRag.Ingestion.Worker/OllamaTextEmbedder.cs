using System.Net.Http.Json;
using System.Text.Json;

namespace LocalRag.Ingestion.Worker;

/// <summary>
/// Embeds text via Ollama's native <c>/api/embed</c> endpoint using a plain
/// <see cref="HttpClient"/> (no Semantic Kernel dependency, per the ingestion
/// worker's dependency graph).
/// </summary>
public sealed class OllamaTextEmbedder : ITextEmbedder
{
    private readonly HttpClient _http;
    private readonly string _endpoint;
    private readonly string _model;

    public OllamaTextEmbedder(HttpClient http, string endpoint, string model)
    {
        _http = http;
        _endpoint = endpoint.TrimEnd('/');
        _model = model;
    }

    public async Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        if (texts.Count == 0)
        {
            return Array.Empty<float[]>();
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, $"{_endpoint}/api/embed")
        {
            Content = JsonContent.Create(new { model = _model, input = texts }),
        };

        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);

        return document.RootElement
            .GetProperty("embeddings")
            .EnumerateArray()
            .Select(e => e.EnumerateArray().Select(x => x.GetSingle()).ToArray())
            .ToList();
    }
}
