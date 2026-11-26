using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class FileLinkResolverTests
{
    private static readonly FileLinkResolver Resolver = new(new FileSourceOptions
    {
        BaseUrl = "https://legacy.example/files",
        StripPrefixes = [@"\\fileserver\docs\", @"D:\Uploads\"],
    });

    [Theory]
    [InlineData("2019/Case 44.pdf")]
    [InlineData(@"2019\Case 44.pdf")]
    [InlineData(@"\\FileServer\Docs\2019\Case 44.pdf")]
    [InlineData(@"d:\uploads\2019\Case 44.pdf")]
    [InlineData("D:/Uploads/2019/Case 44.pdf")]
    [InlineData("  /2019//Case 44.pdf  ")]
    [InlineData("2019/Case%2044.pdf")]
    public void Resolve_NormalizesStoredPathsUnderTheBaseUrl(string link)
    {
        var resolution = Resolver.Resolve(link);

        Assert.Equal(FileLinkResolutionKind.Resolved, resolution.Kind);
        Assert.Equal("https://legacy.example/files/2019/Case%2044.pdf", resolution.Url!.AbsoluteUri);
        Assert.Equal("Case 44.pdf", resolution.FileName);
    }

    [Theory]
    [InlineData("Report #3.pdf", "Report%20%233.pdf")]
    [InlineData("100% done.pdf", "100%25%20done.pdf")]
    [InlineData("a+b.pdf", "a%2Bb.pdf")]
    public void Resolve_EncodesReservedCharactersInFileNames(string link, string expectedPath)
    {
        var resolution = Resolver.Resolve(link);

        Assert.Equal("https://legacy.example/files/" + expectedPath, resolution.Url!.AbsoluteUri);
        Assert.Equal(link, resolution.FileName);
    }

    [Theory]
    [InlineData("مقدمات/فیصلہ 2019.pdf", "مقدمات", "فیصلہ 2019.pdf")]
    [InlineData(@"قضايا\حكم المحكمة.docx", "قضايا", "حكم المحكمة.docx")]
    public void Resolve_PercentEncodesUrduAndArabicNamesAsUtf8(string link, string folder, string fileName)
    {
        var url = Resolver.Resolve(link).Url!;

        Assert.All(url.AbsoluteUri, character => Assert.True(character < 128));
        Assert.Equal(["/", "files/", folder + "/", fileName], url.Segments.Select(Uri.UnescapeDataString));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Resolve_TreatsBlankLinksAsNoFile(string? link) =>
        Assert.Equal(FileLinkResolutionKind.NoLink, Resolver.Resolve(link).Kind);

    [Theory]
    [InlineData("../secret.txt")]
    [InlineData("2019/../../web.config")]
    [InlineData("%2e%2e/secret.txt")]
    [InlineData("2019/%2E%2E/x.pdf")]
    [InlineData("2019/a%2Fb.pdf")]
    [InlineData("a\u0000b.pdf")]
    [InlineData("a%0Ab.pdf")]
    [InlineData(@"\\otherserver\share\a.pdf")]
    [InlineData(@"C:\Windows\win.ini")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://legacy.example/a.pdf")]
    [InlineData("https://legacy.example/files/a.pdf")]
    [InlineData("download.aspx?id=1")]
    [InlineData("/")]
    public void Resolve_RejectsLinksThatAreUnsafeOrNotAllowed(string link)
    {
        var resolution = Resolver.Resolve(link);

        Assert.Equal(FileLinkResolutionKind.Invalid, resolution.Kind);
        Assert.False(string.IsNullOrWhiteSpace(resolution.Error));
        Assert.Null(resolution.Url);
    }

    [Fact]
    public void Resolve_StripsPrefixesOnlyAtAPathBoundary()
    {
        var resolver = new FileLinkResolver(new FileSourceOptions { BaseUrl = "https://legacy.example/", StripPrefixes = [@"\\fileserver\docs"] });

        Assert.Equal("https://legacy.example/2019/a.pdf", resolver.Resolve(@"\\fileserver\docs\2019\a.pdf").Url!.AbsoluteUri);
        Assert.Equal(FileLinkResolutionKind.Invalid, resolver.Resolve(@"\\fileserver\docsarchive\a.pdf").Kind);
    }

    [Fact]
    public void Resolve_AcceptsAbsoluteUrlsOnAllowedHostsWhenEnabled()
    {
        var resolver = new FileLinkResolver(new FileSourceOptions
        {
            BaseUrl = "https://legacy.example/files/",
            AllowedHosts = ["legacy.example", "archive.example"],
            AllowAbsoluteUrls = true,
        });

        Assert.Equal("https://archive.example/2019/Case%201.pdf", resolver.Resolve("https://archive.example/2019/Case 1.pdf").Url!.AbsoluteUri);
        Assert.Equal(FileLinkResolutionKind.Invalid, resolver.Resolve("https://evil.example/a.pdf").Kind);
        Assert.Equal(FileLinkResolutionKind.Invalid, resolver.Resolve("https://user:secret@archive.example/a.pdf").Kind);
        Assert.Equal(FileLinkResolutionKind.Invalid, resolver.Resolve("https://archive.example/2019/../a.pdf").Kind);
    }

    [Fact]
    public void Resolve_KeepsHandlerQueryStringsWhenEnabled()
    {
        var resolver = new FileLinkResolver(new FileSourceOptions { BaseUrl = "https://legacy.example/app/", AllowQueryString = true });

        var url = resolver.Resolve("download.aspx?id=123&name=Case 44").Url!;

        Assert.Equal("https://legacy.example/app/download.aspx?id=123&name=Case%2044", url.AbsoluteUri);
    }

    [Theory]
    [InlineData("https://legacy.example/files/a.pdf", true)]
    [InlineData("http://LEGACY.example/other/a.pdf", true)]
    [InlineData("https://evil.example/a.pdf", false)]
    [InlineData("ftp://legacy.example/a.pdf", false)]
    [InlineData("https://user:pw@legacy.example/a.pdf", false)]
    public void IsAllowed_ChecksSchemeHostAndCredentials(string url, bool allowed) =>
        Assert.Equal(allowed, Resolver.IsAllowed(new Uri(url)));
}
