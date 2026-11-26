using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;

namespace LocalRag.Ingestion.Worker;

/// <summary>A configured file source: its link resolver and the credentials added to its requests.</summary>
public sealed class FileSource
{
    private readonly AuthenticationHeaderValue? _authorization;
    private readonly KeyValuePair<string, string>? _header;

    public FileSource(string id, FileSourceOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(options);
        Id = id;
        Resolver = new FileLinkResolver(options);
        AuthMode = options.Auth.Mode;
        switch (options.Auth.Mode)
        {
            case FileSourceAuthMode.Basic:
                var password = ReadSecret(options.Auth.Password, options.Auth.PasswordFile, "Password");
                _authorization = new AuthenticationHeaderValue(
                    "Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.Auth.UserName}:{password}")));
                break;
            case FileSourceAuthMode.Header:
                _header = new(options.Auth.HeaderName!.Trim(), ReadSecret(options.Auth.HeaderValue, options.Auth.HeaderValueFile, "HeaderValue"));
                break;
        }
    }

    public string Id { get; }

    public FileLinkResolver Resolver { get; }

    public FileSourceAuthMode AuthMode { get; }

    /// <summary>Adds this source's credentials; callers only send requests to allowed hosts.</summary>
    internal void ApplyCredentials(HttpRequestMessage request)
    {
        if (_authorization is not null)
        {
            request.Headers.Authorization = _authorization;
        }
        else if (_header is { } header)
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
    }

    private string ReadSecret(string? value, string? file, string name)
    {
        if (!string.IsNullOrEmpty(value))
        {
            return value;
        }

        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            throw new InvalidOperationException($"Ingestion:FileSources:{Id}:Auth:{name} or {name}File must be set.");
        }

        return File.ReadAllText(file).TrimEnd('\r', '\n');
    }
}

/// <summary>The configured <c>Ingestion:FileSources</c>, looked up case-insensitively by id.</summary>
public sealed class FileSourceRegistry
{
    private readonly Lazy<IReadOnlyDictionary<string, FileSource>> _sources;

    public FileSourceRegistry(IOptions<IngestionOptions> options)
    {
        _sources = new Lazy<IReadOnlyDictionary<string, FileSource>>(() => options.Value.FileSources.ToDictionary(
            entry => entry.Key,
            entry => new FileSource(entry.Key, entry.Value),
            StringComparer.OrdinalIgnoreCase));
    }

    public bool TryGet(string? id, out FileSource source)
    {
        source = null!;
        return !string.IsNullOrWhiteSpace(id) && _sources.Value.TryGetValue(id, out source!);
    }
}
