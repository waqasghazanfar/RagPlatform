using System.Text.RegularExpressions;

namespace LocalRag.Ingestion.Worker;

public enum FileLinkResolutionKind
{
    /// <summary>The column is <c>NULL</c> or blank: the record has no file.</summary>
    NoLink,
    Resolved,

    /// <summary>The link cannot be turned into an allowed URL (<c>InvalidLink</c>); <see cref="FileLinkResolution.Error"/> says why.</summary>
    Invalid,
}

public sealed record FileLinkResolution(FileLinkResolutionKind Kind, Uri? Url = null, string? FileName = null, string? Error = null)
{
    public static FileLinkResolution NoLink { get; } = new(FileLinkResolutionKind.NoLink);

    public static FileLinkResolution Invalid(string error) => new(FileLinkResolutionKind.Invalid, Error: error);
}

/// <summary>
/// Turns a file link stored in a SQL record into an absolute URL under a file source (development plan RF.4):
/// configured prefixes such as <c>\\fileserver\docs\</c> are removed, backslashes become slashes, duplicate
/// slashes collapse, and each path segment is decoded once and percent-encoded as UTF-8 (so Urdu and Arabic
/// names work and already-encoded links are not encoded twice). Traversal, UNC and drive paths, other schemes,
/// control characters and links outside the base URL or the allowed hosts are rejected.
/// </summary>
public sealed partial class FileLinkResolver
{
    private readonly Uri _baseUrl;
    private readonly HashSet<string> _allowedHosts;
    private readonly string[] _stripPrefixes;
    private readonly bool _allowAbsoluteUrls;
    private readonly bool _allowQueryString;

    public FileLinkResolver(FileSourceOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!TryParseBaseUrl(options.BaseUrl, out var baseUrl, out var error))
        {
            throw new ArgumentException(error, nameof(options));
        }

        _baseUrl = baseUrl;
        _allowedHosts = options.AllowedHosts.Length == 0
            ? new HashSet<string>([baseUrl.Host], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(options.AllowedHosts.Select(host => host.Trim()), StringComparer.OrdinalIgnoreCase);
        _stripPrefixes = options.StripPrefixes
            .Where(prefix => !string.IsNullOrWhiteSpace(prefix))
            .Select(prefix => prefix.Trim().Replace('\\', '/'))
            .OrderByDescending(prefix => prefix.Length)
            .ToArray();
        _allowAbsoluteUrls = options.AllowAbsoluteUrls;
        _allowQueryString = options.AllowQueryString;
    }

    public Uri BaseUrl => _baseUrl;

    /// <summary>Validates a file source's base URL: absolute HTTP(S) without credentials, query or fragment.</summary>
    public static bool TryParseBaseUrl(string? value, out Uri baseUrl, out string error)
    {
        baseUrl = null!;
        if (!Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var parsed) ||
            (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
        {
            error = "BaseUrl must be an absolute HTTP or HTTPS URL.";
            return false;
        }

        if (parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
        {
            error = "BaseUrl must not contain credentials, a query string or a fragment.";
            return false;
        }

        baseUrl = parsed.AbsoluteUri.EndsWith('/') ? parsed : new Uri(parsed.AbsoluteUri + "/");
        error = "";
        return true;
    }

    /// <summary>True when <paramref name="url"/> is HTTP(S) and its host is one of the allowed hosts.</summary>
    public bool IsAllowed(Uri url) =>
        url.IsAbsoluteUri &&
        (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps) &&
        url.UserInfo.Length == 0 &&
        _allowedHosts.Contains(url.Host);

    public FileLinkResolution Resolve(string? link)
    {
        if (string.IsNullOrWhiteSpace(link))
        {
            return FileLinkResolution.NoLink;
        }

        var value = link.Trim();
        if (value.Any(char.IsControl))
        {
            return FileLinkResolution.Invalid("The link contains control characters.");
        }

        value = StripPrefix(value.Replace('\\', '/'));

        string? origin = null;
        var scheme = SchemePattern().Match(value);
        if (scheme.Success)
        {
            var schemeName = scheme.Groups["scheme"].Value;
            if (!schemeName.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                !schemeName.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return FileLinkResolution.Invalid($"The '{schemeName}' scheme is not supported; files are downloaded over HTTP(S).");
            }

            if (!_allowAbsoluteUrls)
            {
                return FileLinkResolution.Invalid("Absolute URLs are not allowed for this file source.");
            }

            var authorityStart = scheme.Length;
            var authorityEnd = value.IndexOfAny(['/', '?'], authorityStart);
            var authority = authorityEnd < 0 ? value[authorityStart..] : value[authorityStart..authorityEnd];
            if (!Uri.TryCreate($"{schemeName.ToLowerInvariant()}://{authority}/", UriKind.Absolute, out var originUri) ||
                originUri.UserInfo.Length > 0 ||
                !IsAllowed(originUri))
            {
                return FileLinkResolution.Invalid("The URL's host is not an allowed host for this file source.");
            }

            origin = originUri.GetLeftPart(UriPartial.Authority);
            value = authorityEnd < 0 ? "" : value[authorityEnd..];
        }
        else if (value.StartsWith("//", StringComparison.Ordinal))
        {
            return FileLinkResolution.Invalid("UNC paths must be covered by a configured StripPrefixes entry.");
        }
        else if (DrivePattern().IsMatch(value))
        {
            return FileLinkResolution.Invalid("Drive paths must be covered by a configured StripPrefixes entry.");
        }

        string? query = null;
        var queryStart = value.IndexOf('?');
        if (queryStart >= 0)
        {
            if (!_allowQueryString)
            {
                return FileLinkResolution.Invalid("Query strings are not allowed for this file source.");
            }

            query = value[(queryStart + 1)..];
            value = value[..queryStart];
        }

        var segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return FileLinkResolution.Invalid("The link has no file path.");
        }

        var encodedSegments = new string[segments.Length];
        var fileName = "";
        for (var i = 0; i < segments.Length; i++)
        {
            var decoded = Uri.UnescapeDataString(segments[i]);
            if (decoded is "." or ".." || decoded.Contains('/') || decoded.Contains('\\'))
            {
                return FileLinkResolution.Invalid("The link contains a relative or encoded path segment.");
            }

            if (decoded.Any(char.IsControl))
            {
                return FileLinkResolution.Invalid("The link contains control characters.");
            }

            encodedSegments[i] = Uri.EscapeDataString(decoded);
            fileName = decoded;
        }

        string? encodedQuery = null;
        if (!string.IsNullOrEmpty(query))
        {
            encodedQuery = EncodeQuery(query);
            if (encodedQuery is null)
            {
                return FileLinkResolution.Invalid("The query string contains control characters.");
            }
        }

        var path = string.Join('/', encodedSegments) + (encodedQuery is null ? "" : "?" + encodedQuery);
        var candidate = origin is null ? _baseUrl.AbsoluteUri + path : $"{origin}/{path}";
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var url) || !IsAllowed(url))
        {
            return FileLinkResolution.Invalid("The resolved URL is not on an allowed host.");
        }

        if (origin is null &&
            (!string.Equals(url.GetLeftPart(UriPartial.Authority), _baseUrl.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase) ||
             !url.AbsolutePath.StartsWith(_baseUrl.AbsolutePath, StringComparison.Ordinal)))
        {
            return FileLinkResolution.Invalid("The resolved URL is outside the file source's base URL.");
        }

        return new FileLinkResolution(FileLinkResolutionKind.Resolved, url, fileName);
    }

    private string StripPrefix(string value)
    {
        foreach (var prefix in _stripPrefixes)
        {
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                (prefix.EndsWith('/') || value.Length == prefix.Length || value[prefix.Length] == '/'))
            {
                return value[prefix.Length..];
            }
        }

        return value;
    }

    private static string? EncodeQuery(string query)
    {
        var parts = query.Split('&', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < parts.Length; i++)
        {
            var separator = parts[i].IndexOf('=');
            var name = Uri.UnescapeDataString(separator < 0 ? parts[i] : parts[i][..separator]);
            var value = separator < 0 ? null : Uri.UnescapeDataString(parts[i][(separator + 1)..]);
            if (name.Any(char.IsControl) || (value?.Any(char.IsControl) ?? false))
            {
                return null;
            }

            parts[i] = value is null
                ? Uri.EscapeDataString(name)
                : $"{Uri.EscapeDataString(name)}={Uri.EscapeDataString(value)}";
        }

        return string.Join('&', parts);
    }

    // Two or more letters, so a drive letter such as "D:" is not mistaken for a URL scheme.
    [GeneratedRegex("^(?<scheme>[A-Za-z][A-Za-z0-9+.-]+):(//)?", RegexOptions.CultureInvariant)]
    private static partial Regex SchemePattern();

    [GeneratedRegex("^[A-Za-z]:(/|$)", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePattern();
}
