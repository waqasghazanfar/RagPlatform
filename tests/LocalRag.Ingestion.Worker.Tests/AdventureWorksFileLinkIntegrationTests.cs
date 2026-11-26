using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LocalRag.Data.Sql;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

/// <summary>
/// File-link mappings end to end (development plan RF.11) against the AdventureWorks SQL Server container and an
/// in-process HTTPS file server with Basic authentication: link columns read from a change-tracked table, prefixed
/// Urdu paths, a file shared by two records, a NULL link, invalid and login-protected links, a link change and a row
/// delete reported by change tracking, wrong credentials, and a file that disappears from the server.
/// </summary>
public sealed class AdventureWorksFileLinkIntegrationTests
{
    private const string Table = "LocalRagTest.CaseFile";
    private const string UserName = "svc-reader";
    private const string Password = "file-source-test-password";
    private const string UrduName = "فیصلہ 44.txt";
    private const string UrduText = "مقدمہ نمبر 44 کا فیصلہ: زمین کا تنازعہ لاہور میں طے پایا۔";

    private static readonly IngestionSourceMapping Mapping = new()
    {
        TableName = Table,
        KeyColumn = "CaseId",
        SourceColumn = "FilePath",
        ContentKind = IngestionContentKind.FileLink,
        FileSource = "legacy",
        CitationLabelTemplate = "Case #{KeyValue} ({FileName})",
    };

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task SqlRecordFileParts_ReadRealColumnsAndReplaceOnlyChangedFiles()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();
        var admin = AdventureWorksDatabase.AdminConnectionString();
        Skip.If(admin is null, $"Set {AdventureWorksDatabase.AdminPasswordFileVariable} to create a test table.");
        var name = $"LocalRagParts_{Guid.NewGuid():N}";
        var table = $"dbo.[{name}]";
        await ExecuteAsync(admin!, $"""
            CREATE TABLE {table} (Id int NOT NULL PRIMARY KEY, Title nvarchar(200), Body nvarchar(400), FirstFile nvarchar(400), SecondFile nvarchar(400));
            GRANT SELECT ON OBJECT::{table} TO localrag_reader;
            INSERT INTO {table} VALUES (44, N'Original', N'Record body', N'first.txt', N'second.txt');
            """);
        try
        {
            await using var server = await FileServer.StartAsync(new Dictionary<string, string>
            {
                ["/files/first.txt"] = "First file content",
                ["/files/second.txt"] = "Second file content",
                ["/files/replacement.txt"] = "Replacement file content",
            });
            var sqlOptions = Options.Create(new SqlRepositoryOptions
            {
                ConnectionString = Environment.GetEnvironmentVariable(AdventureWorksDatabase.ConnectionVariable),
                PasswordFile = Environment.GetEnvironmentVariable(AdventureWorksDatabase.PasswordFileVariable),
            });
            var reader = new SqlRecordReader(new ConfiguredSqlConnectionStringProvider(sqlOptions), sqlOptions);
            await Assert.ThrowsAsync<NotSupportedException>(() => reader.ValidateFileColumnsAsync("dbo", name, ["Id"]));
            var mapping = new IngestionSourceMapping
            {
                TableName = table, SchemaName = "dbo", ObjectName = name, KeyColumn = "Id", SourceColumn = "record",
                RecordColumns = ["Body"], RecordMetadataColumns = ["Title"], RecordHeaderTemplate = "Case {Title}",
                RecordFileColumns = [new() { Column = "FirstFile", FileSource = "legacy" }, new() { Column = "SecondFile", FileSource = "legacy" }],
                ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{Title}",
            };
            var options = Options.Create(new IngestionOptions
            {
                FileSources = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["legacy"] = new FileSourceOptions
                    {
                        BaseUrl = server.BaseUrl + "files/",
                        Auth = new FileSourceAuthOptions { Mode = FileSourceAuthMode.Basic, UserName = UserName, Password = Password },
                    },
                },
            });
            var states = new SqlRecordFilePartsTests.PartStates();
            var vectors = new SqlRecordFilePartsTests.VectorStore();
            var embeddings = new SqlRecordFilePartsTests.Embedder();
            var status = new FileLinkIngestionPipelineTests.RecordingStatusStore();
            var chunker = new ChunkEmbedder(new TextChunker(500, 0), embeddings, vectors);
            var files = new FileLinkIngestionPipeline(repository, TestDocumentParserResolver.Create(), chunker,
                new FileLinkIngestionPipelineTests.FakeSyncStateStore(mapping), status, new FileSourceRegistry(options),
                new FileDownloader(new TrustingClientFactory(server.Certificate), options), options,
                NullLogger<FileLinkIngestionPipeline>.Instance, recordFileStates: states);
            var pipeline = new SqlRecordIngestionPipeline(reader, new HtmlDocumentParser(), chunker, status,
                filePipeline: files, fileStates: states, options: options);
            var work = new IngestionWorkItem
            {
                MappingId = table, SourceKey = "44", SourceVersion = "1", Operation = IngestionWorkOperation.Upsert,
            };
            Assert.True((await pipeline.ProcessQueuedAsync(mapping, work)).Succeeded);
            Assert.Equal(["file:FirstFile", "file:SecondFile", "record"], vectors.Parts());
            Assert.All(vectors.Active, chunk => Assert.Equal("Original", chunk.Record!["Title"]));
            await ExecuteAsync(admin!, $"UPDATE {table} SET FirstFile = N'replacement.txt', Title = N'Updated' WHERE Id = 44");
            Assert.True((await pipeline.ProcessQueuedAsync(mapping, work)).Succeeded);
            Assert.Contains(vectors.Active, chunk => chunk.PartKey == "file:FirstFile" && chunk.Text.Contains("Replacement file", StringComparison.Ordinal));
            Assert.Contains(vectors.Active, chunk => chunk.PartKey == "file:SecondFile" && chunk.Text.Contains("Second file", StringComparison.Ordinal));
            Assert.All(vectors.Active, chunk => Assert.Equal("Updated", chunk.Record!["Title"]));
            await ExecuteAsync(admin!, $"DELETE FROM {table} WHERE Id = 44");
            Assert.True((await pipeline.ProcessQueuedAsync(mapping, work)).Succeeded);
            Assert.Empty(vectors.Active);
        }
        finally
        {
            await ExecuteAsync(admin!, $"DROP TABLE {table}");
        }
    }

    [SkippableFact]
    [Trait("Category", IntegrationGuard.Category)]
    public async Task FileLinks_AreIndexedPerRecordAndFollowChangeTracking()
    {
        var repository = await AdventureWorksDatabase.RequireRepositoryAsync();
        var admin = AdventureWorksDatabase.AdminConnectionString();
        Skip.If(admin is null, $"Set {AdventureWorksDatabase.AdminPasswordFileVariable} to create the file-link test table.");

        await ExecuteAsync(admin!, $"""
            IF SCHEMA_ID(N'LocalRagTest') IS NULL EXEC(N'CREATE SCHEMA LocalRagTest');
            IF OBJECT_ID(N'{Table}') IS NOT NULL DROP TABLE {Table};
            CREATE TABLE {Table} (CaseId int NOT NULL PRIMARY KEY, Title nvarchar(200) NOT NULL, FilePath nvarchar(400) NULL);
            ALTER TABLE {Table} ENABLE CHANGE_TRACKING;
            GRANT VIEW CHANGE TRACKING ON OBJECT::{Table} TO localrag_reader;
            INSERT INTO {Table} (CaseId, Title, FilePath) VALUES
                (44, N'Land dispute', N'\\fileserver\docs\2019\{UrduName}'),
                (45, N'Appeal', N'2019/Shared ruling.txt'),
                (46, N'Second appeal', N'2019\Shared ruling.txt'),
                (47, N'No file yet', NULL),
                (48, N'Bad link', N'..\..\web.config'),
                (49, N'Restricted', N'2019/restricted.txt');
            """);
        try
        {
            await using var server = await FileServer.StartAsync(new Dictionary<string, string>
            {
                [$"/files/2019/{UrduName}"] = UrduText,
                ["/files/2019/Shared ruling.txt"] = "The appeal court upheld the land ruling for cases 45 and 46.",
                ["/files/2020/Amended 44.txt"] = "Amended judgement for case 44 issued in 2020 after review.",
            });
            var fixture = new PipelineFixture(repository, server, Password);

            var startVersion = await repository.GetCurrentChangeVersionAsync();
            var keys = await repository.GetSnapshotKeysAsync(Table, Mapping.KeyColumn, 100, null);
            Assert.Equal(["44", "45", "46", "47", "48", "49"], keys);
            var results = new Dictionary<string, IngestionProcessingResult>();
            foreach (var key in keys)
            {
                results[key] = await fixture.ProcessAsync(key, IngestionWorkOperation.Upsert);
            }

            var urdu = fixture.VectorStore.Upserted.Single(chunk => chunk.SourceKey == "44");
            Assert.Contains("زمین کا تنازعہ", urdu.Text);
            Assert.Equal($"Case #44 ({UrduName})", urdu.Label);
            Assert.Equal($"{server.BaseUrl}files/2019/{Uri.EscapeDataString(UrduName)}", urdu.Url);
            var shared = fixture.VectorStore.Upserted.Where(chunk => chunk.SourceKey is "45" or "46").ToArray();
            Assert.Equal(["45", "46"], shared.Select(chunk => chunk.SourceKey).Order());
            Assert.Single(shared.Select(chunk => chunk.Url).Distinct());
            Assert.True(results["47"].Succeeded);
            Assert.DoesNotContain(fixture.VectorStore.Upserted, chunk => chunk.SourceKey == "47");
            Assert.Contains("InvalidLink", results["48"].Error);
            Assert.Contains("LoginPage", results["49"].Error);
            Assert.All(server.Requests, request => Assert.Equal(UserName, request.User));

            await ExecuteAsync(admin!, $"UPDATE {Table} SET FilePath = N'2020/Amended 44.txt' WHERE CaseId = 44; DELETE FROM {Table} WHERE CaseId = 45;");
            var changes = await repository.GetChangedRowsAsync(Table, Mapping.KeyColumn, startVersion, await repository.GetCurrentChangeVersionAsync(), 100, null);
            Assert.Equal([("44", "U"), ("45", "D")], changes.Select(change => (change.Key, change.Operation)).Order());
            foreach (var change in changes)
            {
                Assert.True((await fixture.ProcessAsync(change.Key, change.Operation == "D" ? IngestionWorkOperation.Delete : IngestionWorkOperation.Upsert)).Succeeded);
            }

            var amended = fixture.VectorStore.Upserted[^1];
            Assert.Equal("44", amended.SourceKey);
            Assert.Equal($"{server.BaseUrl}files/2020/Amended%2044.txt", amended.Url);
            Assert.Contains(fixture.VectorStore.Deletes, delete => delete.SourceKey == "44" && delete.ExceptVersion == amended.SourceVersion);
            Assert.Contains(fixture.VectorStore.Deletes, delete => delete.SourceKey == "45" && delete.ExceptVersion is null);

            server.Files.TryRemove("/files/2019/Shared ruling.txt", out _);
            var firstMissing = await fixture.ProcessAsync("46", IngestionWorkOperation.Upsert);
            Assert.Contains("FileNotFound", firstMissing.Error);
            Assert.True(fixture.SyncState.Contains("46"));
            await fixture.ProcessAsync("46", IngestionWorkOperation.Upsert);
            Assert.False(fixture.SyncState.Contains("46"));
            Assert.Contains(fixture.VectorStore.Deletes, delete => delete.SourceKey == "46" && delete.ExceptVersion is null);

            var wrongCredentials = new PipelineFixture(repository, server, "wrong-password");
            Assert.Contains("AccessDenied", (await wrongCredentials.ProcessAsync("44", IngestionWorkOperation.Upsert)).Error);
        }
        finally
        {
            await ExecuteAsync(admin!, $"IF OBJECT_ID(N'{Table}') IS NOT NULL DROP TABLE {Table}; IF SCHEMA_ID(N'LocalRagTest') IS NOT NULL DROP SCHEMA LocalRagTest;");
        }
    }

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private sealed class PipelineFixture
    {
        private readonly FileLinkIngestionPipeline _pipeline;

        public PipelineFixture(ISqlRepository repository, FileServer server, string password)
        {
            var options = Options.Create(new IngestionOptions
            {
                FileMissingDeleteAfter = 2,
                FileSources = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["legacy"] = new FileSourceOptions
                    {
                        BaseUrl = server.BaseUrl + "files/",
                        StripPrefixes = [@"\\fileserver\docs\"],
                        Auth = new FileSourceAuthOptions { Mode = FileSourceAuthMode.Basic, UserName = UserName, Password = password },
                    },
                },
            });
            Assert.True(new IngestionOptionsValidator().Validate(null, options.Value).Succeeded);
            _pipeline = new FileLinkIngestionPipeline(
                repository,
                TestDocumentParserResolver.Create(),
                new ChunkEmbedder(new TextChunker(500, 0), new FileLinkIngestionPipelineTests.FakeTextEmbedder(), VectorStore),
                SyncState,
                new FileLinkIngestionPipelineTests.RecordingStatusStore(),
                new FileSourceRegistry(options),
                new FileDownloader(new TrustingClientFactory(server.Certificate), options),
                options,
                NullLogger<FileLinkIngestionPipeline>.Instance);
        }

        public FileLinkIngestionPipelineTests.RecordingVectorStore VectorStore { get; } = new();

        public FileLinkIngestionPipelineTests.FakeSyncStateStore SyncState { get; } = new(Mapping);

        public Task<IngestionProcessingResult> ProcessAsync(string key, IngestionWorkOperation operation) =>
            _pipeline.ProcessQueuedAsync(Mapping, new IngestionWorkItem
            {
                MappingId = Table,
                SourceKey = key,
                SourceVersion = "1",
                Operation = operation,
            });
    }

    private sealed class TrustingClientFactory(X509Certificate2 certificate) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            SslOptions = { RemoteCertificateValidationCallback = (_, presented, _, _) => presented?.GetCertHashString() == certificate.Thumbprint },
        });
    }

    /// <summary>An HTTPS file server on a random loopback port that requires Basic authentication.</summary>
    private sealed class FileServer : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private FileServer(WebApplication app, X509Certificate2 certificate, string baseUrl, IDictionary<string, string> files)
        {
            _app = app;
            Certificate = certificate;
            BaseUrl = baseUrl;
            foreach (var (path, text) in files)
            {
                Files[path] = Encoding.UTF8.GetBytes(text);
            }
        }

        public X509Certificate2 Certificate { get; }

        public string BaseUrl { get; }

        public ConcurrentDictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);

        public ConcurrentQueue<(string Path, string? User)> Requests { get; } = new();

        public static async Task<FileServer> StartAsync(IDictionary<string, string> files)
        {
            var certificate = CreateCertificate();
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
            var app = builder.Build();
            FileServer? server = null;
            app.Run(async context =>
            {
                var path = context.Request.Path.Value ?? "";
                var user = ReadBasicUser(context.Request.Headers.Authorization.ToString());
                server!.Requests.Enqueue((path, user?.Name));
                if (user is not { Name: UserName, Password: Password })
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    context.Response.Headers.WWWAuthenticate = "Basic realm=\"files\"";
                    return;
                }

                if (path == "/files/2019/restricted.txt")
                {
                    context.Response.Redirect("/Account/Login.aspx?ReturnUrl=%2ffiles%2f2019%2frestricted.txt");
                    return;
                }

                if (!server.Files.TryGetValue(path, out var content))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                context.Response.ContentType = "text/plain; charset=utf-8";
                await context.Response.Body.WriteAsync(content);
            });
            await app.StartAsync();
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
            server = new FileServer(app, certificate, address.TrimEnd('/') + "/", files);
            return server;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
            Certificate.Dispose();
        }

        private static (string Name, string Password)? ReadBasicUser(string header)
        {
            if (!header.StartsWith("Basic ", StringComparison.Ordinal))
            {
                return null;
            }

            var pair = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..])).Split(':', 2);
            return pair.Length == 2 ? (pair[0], pair[1]) : null;
        }

        private static X509Certificate2 CreateCertificate()
        {
            using var key = RSA.Create(2048);
            var request = new CertificateRequest("CN=localrag-file-source-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], critical: false));
            using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
            // SChannel on Windows cannot use an ephemeral key for a server certificate, so it is round-tripped through PKCS#12.
            return X509CertificateLoader.LoadPkcs12(ephemeral.Export(X509ContentType.Pkcs12), password: null);
        }
    }
}
