namespace LocalRag.Ingestion.Worker;

/// <summary>
/// A web server that serves the files linked from SQL records (<c>Ingestion:FileSources:{id}</c>). Links are
/// resolved against <see cref="BaseUrl"/> and downloaded over HTTP(S) only; the worker never mounts shares.
/// </summary>
public sealed class FileSourceOptions
{
    /// <summary>Absolute HTTP(S) address that relative links are joined to, for example <c>https://legacy/files/</c>.</summary>
    public string BaseUrl { get; init; } = "";

    /// <summary>Host names that links and redirects may reach. Defaults to the host of <see cref="BaseUrl"/>.</summary>
    public string[] AllowedHosts { get; init; } = [];

    /// <summary>
    /// Leading parts removed from stored links before they are joined to the base URL, compared
    /// case-insensitively with either slash style, for example <c>\\fileserver\docs\</c> or <c>D:\Uploads\</c>.
    /// </summary>
    public string[] StripPrefixes { get; init; } = [];

    /// <summary>Accept links that are already absolute HTTP(S) URLs (their host must be allowed). Off by default.</summary>
    public bool AllowAbsoluteUrls { get; init; }

    /// <summary>Accept query strings, for handler links such as <c>download.aspx?id=123</c>. Off by default.</summary>
    public bool AllowQueryString { get; init; }

    public FileSourceAuthOptions Auth { get; init; } = new();
}

public enum FileSourceAuthMode
{
    None,

    /// <summary>HTTP Basic authentication with a read-only service account; HTTPS only.</summary>
    Basic,

    /// <summary>A fixed request header such as an API key or bearer token; HTTPS only.</summary>
    Header,
}

/// <summary>
/// Credentials for a file source. Secrets come from configuration or environment variables, or from a file
/// (<c>PasswordFile</c>, <c>HeaderValueFile</c>), and are never logged or stored with the indexed content.
/// </summary>
public sealed class FileSourceAuthOptions
{
    public FileSourceAuthMode Mode { get; init; } = FileSourceAuthMode.None;

    public string? UserName { get; init; }

    public string? Password { get; init; }

    public string? PasswordFile { get; init; }

    /// <summary>Header name for <see cref="FileSourceAuthMode.Header"/>, for example <c>Authorization</c> or <c>X-Api-Key</c>.</summary>
    public string? HeaderName { get; init; }

    public string? HeaderValue { get; init; }

    public string? HeaderValueFile { get; init; }
}
