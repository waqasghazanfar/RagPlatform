using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class FileDownloaderTests
{
    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n");
    private static readonly Uri FileUrl = new("https://legacy.example/files/2019/Case%2044.pdf");

    [Fact]
    public async Task DownloadAsync_ReturnsTheFileAndItsName()
    {
        var handler = new RoutingHandler(_ => File(Pdf));

        var result = await CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null);

        Assert.False(result.NotModified);
        Assert.Equal(Pdf, result.Content);
        Assert.Equal("Case 44.pdf", result.FileName);
    }

    [Fact]
    public async Task DownloadAsync_PrefersTheContentDispositionFileName()
    {
        var handler = new RoutingHandler(_ =>
        {
            var response = File(Pdf);
            response.Content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileNameStar = "فیصلہ.pdf" };
            return response;
        });

        var result = await CreateDownloader(handler).DownloadAsync(Source(), new Uri("https://legacy.example/files/get.aspx"), null, null);

        Assert.Equal("فیصلہ.pdf", result.FileName);
    }

    [Fact]
    public async Task DownloadAsync_FollowsRedirectsWithinAllowedHosts()
    {
        var handler = new RoutingHandler(request => request.RequestUri!.AbsolutePath == "/files/old.pdf"
            ? Redirect("https://archive.example/2019/new.pdf")
            : File(Pdf));
        var source = Source(new FileSourceOptions { BaseUrl = "https://legacy.example/files/", AllowedHosts = ["legacy.example", "archive.example"] });

        var result = await CreateDownloader(handler).DownloadAsync(source, new Uri("https://legacy.example/files/old.pdf"), null, null);

        Assert.Equal(Pdf, result.Content);
        Assert.Equal(["https://legacy.example/files/old.pdf", "https://archive.example/2019/new.pdf"], handler.RequestedUrls);
    }

    [Theory]
    [InlineData("https://evil.example/a.pdf", FileFetchFailureReason.RedirectRejected)]
    [InlineData("/Account/Login.aspx?ReturnUrl=%2ffiles%2fa.pdf", FileFetchFailureReason.LoginPage)]
    [InlineData("https://legacy.example/sso/start?returnUrl=x", FileFetchFailureReason.LoginPage)]
    public async Task DownloadAsync_RejectsRedirectsOutsideAllowedHostsOrToLoginPages(string location, FileFetchFailureReason reason)
    {
        var handler = new RoutingHandler(_ => Redirect(location));

        var exception = await Assert.ThrowsAsync<FileFetchException>(() => CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null));

        Assert.Equal(reason, exception.Reason);
        Assert.Single(handler.RequestedUrls);
    }

    [Fact]
    public async Task DownloadAsync_StopsAfterThreeRedirects()
    {
        var count = 0;
        var handler = new RoutingHandler(_ => Redirect($"https://legacy.example/files/hop{++count}.pdf"));

        var exception = await Assert.ThrowsAsync<FileFetchException>(() => CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null));

        Assert.Equal(FileFetchFailureReason.RedirectRejected, exception.Reason);
        Assert.Equal(FileDownloader.MaximumRedirects + 1, handler.RequestedUrls.Count);
    }

    [Fact]
    public async Task DownloadAsync_NeverSendsCredentialsToAnHttpRedirect()
    {
        var handler = new RoutingHandler(_ => Redirect("http://legacy.example/files/a.pdf"));
        var source = Source(BasicOptions());

        var exception = await Assert.ThrowsAsync<FileFetchException>(() => CreateDownloader(handler).DownloadAsync(source, FileUrl, null, null));

        Assert.Equal(FileFetchFailureReason.RedirectRejected, exception.Reason);
        Assert.Single(handler.RequestedUrls);
    }

    [Fact]
    public async Task DownloadAsync_NeverSendsCredentialsToAPlainHttpLink()
    {
        var handler = new RoutingHandler(_ => File(Pdf));

        var exception = await Assert.ThrowsAsync<FileFetchException>(
            () => CreateDownloader(handler).DownloadAsync(Source(BasicOptions()), new Uri("http://legacy.example/files/a.pdf"), null, null));

        Assert.Equal(FileFetchFailureReason.InvalidLink, exception.Reason);
        Assert.Empty(handler.RequestedUrls);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\" encoding=\"utf-8\"?><invoice id=\"17\"><total>42</total></invoice>", "application/xml")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><text>Site plan</text></svg>", "image/svg+xml")]
    public async Task DownloadAsync_AcceptsMarkupFilesThatAreNotHtmlPages(string body, string contentType)
    {
        var handler = new RoutingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes(body)) { Headers = { ContentType = new MediaTypeHeaderValue(contentType) } },
        });

        var result = await CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null);

        Assert.Equal(body, Encoding.UTF8.GetString(result.Content));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, FileFetchFailureReason.FileNotFound)]
    [InlineData(HttpStatusCode.Gone, FileFetchFailureReason.FileNotFound)]
    [InlineData(HttpStatusCode.Unauthorized, FileFetchFailureReason.AccessDenied)]
    [InlineData(HttpStatusCode.Forbidden, FileFetchFailureReason.AccessDenied)]
    [InlineData(HttpStatusCode.ServiceUnavailable, FileFetchFailureReason.Unavailable)]
    [InlineData(HttpStatusCode.TooManyRequests, FileFetchFailureReason.Unavailable)]
    [InlineData(HttpStatusCode.BadRequest, FileFetchFailureReason.HttpError)]
    public async Task DownloadAsync_MapsStatusCodesToReasons(HttpStatusCode status, FileFetchFailureReason reason)
    {
        var handler = new RoutingHandler(_ => new HttpResponseMessage(status));

        var exception = await Assert.ThrowsAsync<FileFetchException>(() => CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null));

        Assert.Equal(reason, exception.Reason);
        Assert.Equal(reason == FileFetchFailureReason.Unavailable, exception.IsTransient);
        Assert.StartsWith($"{reason}: ", exception.Message);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("application/octet-stream")]
    public async Task DownloadAsync_ReportsAnHtmlPageAsALoginPage(string contentType)
    {
        var handler = new RoutingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(Encoding.UTF8.GetBytes("<!DOCTYPE html><html><body><form>Sign in</form></body></html>"))
            {
                Headers = { ContentType = new MediaTypeHeaderValue(contentType) },
            },
        });

        var exception = await Assert.ThrowsAsync<FileFetchException>(() => CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null));

        Assert.Equal(FileFetchFailureReason.LoginPage, exception.Reason);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DownloadAsync_RejectsFilesOverTheSizeLimit(bool declareLength)
    {
        var handler = new RoutingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = declareLength ? new ByteArrayContent(new byte[64]) : new StreamContent(new UnseekableStream(new byte[64])),
        });

        var exception = await Assert.ThrowsAsync<FileFetchException>(
            () => CreateDownloader(handler, new IngestionOptions { MaxFileBytes = 32 }).DownloadAsync(Source(), FileUrl, null, null));

        Assert.Equal(FileFetchFailureReason.TooLarge, exception.Reason);
    }

    [Fact]
    public async Task DownloadAsync_SendsStoredValidatorsAndReportsNotModified()
    {
        var lastModified = new DateTimeOffset(2026, 11, 1, 8, 0, 0, TimeSpan.Zero);
        var handler = new RoutingHandler(request =>
        {
            Assert.Equal("\"v1\"", request.Headers.IfNoneMatch.Single().ToString());
            Assert.Equal(lastModified, request.Headers.IfModifiedSince);
            return new HttpResponseMessage(HttpStatusCode.NotModified);
        });

        var result = await CreateDownloader(handler).DownloadAsync(Source(), FileUrl, "\"v1\"", lastModified);

        Assert.True(result.NotModified);
    }

    [Fact]
    public async Task DownloadAsync_TreatsAnUnrequestedNotModifiedAsAnError()
    {
        var handler = new RoutingHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));

        var exception = await Assert.ThrowsAsync<FileFetchException>(() => CreateDownloader(handler).DownloadAsync(Source(), FileUrl, null, null));

        Assert.Equal(FileFetchFailureReason.HttpError, exception.Reason);
    }

    [Fact]
    public async Task DownloadAsync_AddsBasicOrHeaderCredentials()
    {
        AuthenticationHeaderValue? basic = null;
        string? apiKey = null;
        var handler = new RoutingHandler(request =>
        {
            basic ??= request.Headers.Authorization;
            apiKey ??= request.Headers.TryGetValues("X-Api-Key", out var values) ? values.Single() : null;
            return File(Pdf);
        });
        var downloader = CreateDownloader(handler);

        await downloader.DownloadAsync(Source(BasicOptions()), FileUrl, null, null);
        await downloader.DownloadAsync(
            Source(new FileSourceOptions
            {
                BaseUrl = "https://legacy.example/files/",
                Auth = new FileSourceAuthOptions { Mode = FileSourceAuthMode.Header, HeaderName = "X-Api-Key", HeaderValue = "key-123" },
            }),
            FileUrl,
            null,
            null);

        Assert.Equal("Basic", basic!.Scheme);
        Assert.Equal("svc-reader:p@ss:word", Encoding.UTF8.GetString(Convert.FromBase64String(basic.Parameter!)));
        Assert.Equal("key-123", apiKey);
    }

    [Theory]
    [InlineData("https://legacy.example/Account/Login.aspx", true)]
    [InlineData("https://legacy.example/auth/signin", true)]
    [InlineData("https://legacy.example/files/login-guide.pdf", false)]
    [InlineData("https://legacy.example/files/Case.pdf?version=2", false)]
    public void IsLoginPage_MatchesLoginPathsButNotFilesNamedLikeThem(string url, bool expected) =>
        Assert.Equal(expected, FileDownloader.IsLoginPage(new Uri(url)));

    private static FileSourceOptions BasicOptions() => new()
    {
        BaseUrl = "https://legacy.example/files/",
        Auth = new FileSourceAuthOptions { Mode = FileSourceAuthMode.Basic, UserName = "svc-reader", Password = "p@ss:word" },
    };

    private static FileSource Source(FileSourceOptions? options = null) =>
        new("legacy", options ?? new FileSourceOptions { BaseUrl = "https://legacy.example/files/" });

    private static FileDownloader CreateDownloader(RoutingHandler handler, IngestionOptions? options = null) =>
        new(new SingleClientFactory(handler), Options.Create(options ?? new IngestionOptions()));

    private static HttpResponseMessage File(byte[] content) => new(HttpStatusCode.OK)
    {
        Content = new ByteArrayContent(content) { Headers = { ContentType = new MediaTypeHeaderValue("application/pdf") } },
    };

    private static HttpResponseMessage Redirect(string location) => new(HttpStatusCode.Found)
    {
        Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) },
    };

    internal sealed class SingleClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    internal sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> RequestedUrls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class UnseekableStream(byte[] content) : MemoryStream(content)
    {
        public override bool CanSeek => false;
    }
}
