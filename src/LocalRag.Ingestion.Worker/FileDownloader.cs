using System.Net;
using System.Net.Http.Headers;
using LocalRag.Documents.Parsing;
using Microsoft.Extensions.Options;
using DetectedFormat = LocalRag.Documents.Parsing.DocumentFormat;

namespace LocalRag.Ingestion.Worker;

/// <summary>A downloaded file, or <see cref="NotModified"/> when the stored validators still match.</summary>
public sealed record FileDownloadResult(
    bool NotModified,
    byte[] Content,
    string FileName,
    string? ETag,
    DateTimeOffset? LastModifiedUtc);

/// <summary>
/// Downloads linked files from a file source (development plan RF.5 and RF.6). Redirects are followed manually,
/// at most three times and only to allowed hosts (never from HTTPS to HTTP with credentials); a redirect to a
/// login path or an HTML response where a file is expected is reported as <see cref="FileFetchFailureReason.LoginPage"/>
/// and never indexed. Responses are capped at <c>Ingestion:MaxFileBytes</c> and requests are conditional when
/// validators from the last download are known.
/// </summary>
public sealed class FileDownloader
{
    public const string HttpClientName = "FileSources";
    public const int MaximumRedirects = 3;

    private static readonly HashSet<string> LoginPageNames = new(["login", "logon", "signin", "sign-in", "sign_in"], StringComparer.OrdinalIgnoreCase);
    private static readonly string[] ReturnUrlParameters = ["returnurl", "return_url", "redirect_uri", "continue"];
    private readonly IHttpClientFactory _httpClients;
    private readonly long _maxBytes;
    private readonly TimeSpan _timeout;

    public FileDownloader(IHttpClientFactory httpClients, IOptions<IngestionOptions> options)
    {
        _httpClients = httpClients;
        _maxBytes = options.Value.MaxFileBytes;
        _timeout = options.Value.FileDownloadTimeout;
    }

    public async Task<FileDownloadResult> DownloadAsync(
        FileSource source,
        Uri url,
        string? etag,
        DateTimeOffset? lastModifiedUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(url);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);
        try
        {
            return await DownloadCoreAsync(source, url, etag, lastModifiedUtc, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new FileFetchException(FileFetchFailureReason.Unavailable, $"The download did not finish within {_timeout}.", exception);
        }
    }

    private async Task<FileDownloadResult> DownloadCoreAsync(
        FileSource source,
        Uri url,
        string? etag,
        DateTimeOffset? lastModifiedUtc,
        CancellationToken cancellationToken)
    {
        var http = _httpClients.CreateClient(HttpClientName);
        var conditional = !string.IsNullOrEmpty(etag) || lastModifiedUtc is not null;
        var current = url;
        for (var redirects = 0; ; redirects++)
        {
            EnsureAllowed(source, current);
            if (source.AuthMode != FileSourceAuthMode.None && current.Scheme != Uri.UriSchemeHttps)
            {
                // An allowed absolute link may still use http; credentials must never travel in clear text.
                throw new FileFetchException(FileFetchFailureReason.InvalidLink, "The link uses plain HTTP, but this file source sends credentials only over HTTPS.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            source.ApplyCredentials(request);
            if (!string.IsNullOrEmpty(etag) && EntityTagHeaderValue.TryParse(etag, out var entityTag))
            {
                request.Headers.IfNoneMatch.Add(entityTag);
            }

            if (lastModifiedUtc is { } since)
            {
                request.Headers.IfModifiedSince = since;
            }

            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception)
            {
                throw new FileFetchException(FileFetchFailureReason.Unavailable, $"The file server could not be reached ({exception.HttpRequestError}).", exception);
            }

            using (response)
            {
                if (IsRedirect(response.StatusCode))
                {
                    current = GetRedirectTarget(source, current, response, redirects);
                    continue;
                }

                return await ReadResponseAsync(current, response, conditional, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void EnsureAllowed(FileSource source, Uri url)
    {
        if (!source.Resolver.IsAllowed(url))
        {
            throw new FileFetchException(FileFetchFailureReason.RedirectRejected, $"'{url.Host}' is not an allowed host for file source '{source.Id}'.");
        }
    }

    private static Uri GetRedirectTarget(FileSource source, Uri current, HttpResponseMessage response, int redirects)
    {
        if (response.Headers.Location is not { } location)
        {
            throw new FileFetchException(FileFetchFailureReason.HttpError, $"The server answered {(int)response.StatusCode} without a Location header.");
        }

        var target = location.IsAbsoluteUri ? location : new Uri(current, location);
        if (IsLoginPage(target))
        {
            throw new FileFetchException(FileFetchFailureReason.LoginPage, "The server redirected to a login page; check the file source's authentication.");
        }

        if (redirects >= MaximumRedirects)
        {
            throw new FileFetchException(FileFetchFailureReason.RedirectRejected, $"More than {MaximumRedirects} redirects.");
        }

        if (source.AuthMode != FileSourceAuthMode.None && target.Scheme != Uri.UriSchemeHttps)
        {
            throw new FileFetchException(FileFetchFailureReason.RedirectRejected, "A redirect would send credentials over plain HTTP.");
        }

        EnsureAllowed(source, target);
        return target;
    }

    private async Task<FileDownloadResult> ReadResponseAsync(
        Uri url,
        HttpResponseMessage response,
        bool conditional,
        CancellationToken cancellationToken)
    {
        var status = (int)response.StatusCode;
        if (response.StatusCode == HttpStatusCode.NotModified && conditional)
        {
            return new FileDownloadResult(true, [], FileNameOf(url, response), response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
        }

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            throw new FileFetchException(FileFetchFailureReason.FileNotFound, $"The server answered {status}.");
        }

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.ProxyAuthenticationRequired)
        {
            throw new FileFetchException(FileFetchFailureReason.AccessDenied, $"The server answered {status}; check the file source's authentication.");
        }

        if (status >= 500 || response.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
        {
            throw new FileFetchException(FileFetchFailureReason.Unavailable, $"The server answered {status}.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new FileFetchException(FileFetchFailureReason.HttpError, $"The server answered {status}.");
        }

        var mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is "text/html" or "application/xhtml+xml")
        {
            throw new FileFetchException(FileFetchFailureReason.LoginPage, "The server returned an HTML page instead of a file.");
        }

        var content = await ReadCappedAsync(response.Content, cancellationToken).ConfigureAwait(false);
        if (LooksLikeHtmlPage(content))
        {
            throw new FileFetchException(FileFetchFailureReason.LoginPage, "The server returned an HTML page instead of a file.");
        }

        return new FileDownloadResult(false, content, FileNameOf(url, response), response.Headers.ETag?.ToString(), response.Content.Headers.LastModified);
    }

    /// <summary>
    /// An HTML document served with another content type (some servers send login pages as octet-stream). Other
    /// markup, such as XML or SVG files, is content and is indexed as text.
    /// </summary>
    internal static bool LooksLikeHtmlPage(byte[] content)
    {
        if (DocumentFormatDetector.Detect(content) != DetectedFormat.Html)
        {
            return false;
        }

        var head = System.Text.Encoding.UTF8.GetString(content, 0, Math.Min(content.Length, 2048)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return head.StartsWith("<!doctype html", StringComparison.OrdinalIgnoreCase) ||
            head.Contains("<html", StringComparison.OrdinalIgnoreCase);
    }

    private async Task<byte[]> ReadCappedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long length && length > _maxBytes)
        {
            throw new FileFetchException(FileFetchFailureReason.TooLarge, $"The file is {length} bytes; Ingestion:MaxFileBytes is {_maxBytes}.");
        }

        try
        {
            await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > _maxBytes)
                {
                    throw new FileFetchException(FileFetchFailureReason.TooLarge, $"The file exceeds Ingestion:MaxFileBytes ({_maxBytes} bytes).");
                }

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
        catch (IOException exception)
        {
            throw new FileFetchException(FileFetchFailureReason.Unavailable, "The download was interrupted.", exception);
        }
    }

    private static string FileNameOf(Uri url, HttpResponseMessage response)
    {
        var disposition = response.Content.Headers.ContentDisposition;
        var name = disposition?.FileNameStar ?? disposition?.FileName;
        if (!string.IsNullOrWhiteSpace(name))
        {
            return Path.GetFileName(name.Trim('"'));
        }

        var segment = url.Segments.Length > 0 ? url.Segments[^1] : "";
        return Uri.UnescapeDataString(segment.TrimEnd('/'));
    }

    /// <summary>
    /// A redirect target is a login page when a path segment is named like one (<c>/Account/Login.aspx</c>) or the
    /// query carries a return address (<c>?ReturnUrl=</c>); a file merely named <c>login-guide.pdf</c> is not.
    /// </summary>
    internal static bool IsLoginPage(Uri target)
    {
        if (target.Segments.Select(segment => Path.GetFileNameWithoutExtension(Uri.UnescapeDataString(segment.Trim('/'))))
            .Any(LoginPageNames.Contains))
        {
            return true;
        }

        return target.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(parameter => Uri.UnescapeDataString(parameter.Split('=', 2)[0]))
            .Any(name => ReturnUrlParameters.Contains(name, StringComparer.OrdinalIgnoreCase));
    }

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
