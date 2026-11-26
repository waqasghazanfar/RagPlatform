using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Documents.Parsing;
using LocalRag.Shared;
using LocalRag.SyncState;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace LocalRag.Ingestion.Worker.Tests;

public sealed class SqlRecordFilePartsTests
{
    [Fact]
    public async Task MultipleParts_RecheckReplaceRemoveAndDeleteIndependently()
    {
        var fixture = new Fixture();
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        Assert.Equal(["file:First", "file:Second", "record"], fixture.Vectors.Parts());
        Assert.All(fixture.Vectors.Active.Where(chunk => chunk.PartKey!.StartsWith("file:", StringComparison.Ordinal)), chunk =>
        {
            Assert.Equal("Original", chunk.Record!["Title"]);
            Assert.StartsWith("https://files.test/", chunk.Url);
        });
        Assert.Equal("Original first.txt", fixture.Vectors.Active.Single(chunk => chunk.PartKey == "file:First").Label);
        Assert.Contains(fixture.Embeddings.Texts, text => text.StartsWith("Case Original\nFirst file", StringComparison.Ordinal));

        var filesEmbedded = fixture.Embeddings.Texts.Count(text => text.Contains("file content", StringComparison.Ordinal));
        Assert.True((await fixture.ProcessAsync(IngestionDetectorRunner.FileRecheckVersionPrefix + "1")).Succeeded);
        Assert.Equal(filesEmbedded, fixture.Embeddings.Texts.Count(text => text.Contains("file content", StringComparison.Ordinal)));
        Assert.Contains(("first.txt", "\"v1\""), fixture.Requests);
        Assert.Contains(("second.txt", "\"v1\""), fixture.Requests);

        fixture.Record["First"] = "replacement.txt";
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        Assert.Contains(fixture.Vectors.Active, chunk => chunk.PartKey == "file:First" && chunk.Text.Contains("Replacement file", StringComparison.Ordinal));
        Assert.Contains(fixture.Vectors.Active, chunk => chunk.PartKey == "file:Second" && chunk.Text.Contains("Second file", StringComparison.Ordinal));

        fixture.Record["First"] = null;
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        Assert.Equal(["file:Second", "record"], fixture.Vectors.Parts());
        Assert.Null(await fixture.States.GetAsync(fixture.Scope, fixture.Mapping.TableName, "44", "file:First"));

        Assert.True((await fixture.ProcessAsync(operation: IngestionWorkOperation.Delete)).Succeeded);
        Assert.Empty(fixture.Vectors.Active);
        Assert.Null(await fixture.States.GetAsync(fixture.Scope, fixture.Mapping.TableName, "44", "file:Second"));
    }

    [Fact]
    public async Task MetadataChanges_RedownloadFilesAndDoNotKeepStalePartsOnFailure()
    {
        var fixture = new Fixture();
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        fixture.Requests.Clear();
        fixture.Record["Title"] = "Changed";
        fixture.FailSecond = true;

        var result = await fixture.ProcessAsync();

        Assert.False(result.Succeeded);
        Assert.False(result.PermanentFailure);
        Assert.Contains("Second", result.Error);
        Assert.Contains(("first.txt", (string?)null), fixture.Requests);
        Assert.Contains(("second.txt", (string?)null), fixture.Requests);
        Assert.DoesNotContain(fixture.Vectors.Active, chunk => chunk.PartKey == "file:Second");
        Assert.All(fixture.Vectors.Active, chunk => Assert.Equal("Changed", chunk.Record!["Title"]));
        Assert.Contains(fixture.Embeddings.Texts, text => text.StartsWith("Case Changed\nFirst file", StringComparison.Ordinal));
        Assert.Single(fixture.Statuses.Failures);

        fixture.FailSecond = false;
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        Assert.Equal(["file:First", "file:Second", "record"], fixture.Vectors.Parts());
        Assert.All(fixture.Vectors.Active, chunk => Assert.Equal("Changed", chunk.Record!["Title"]));
    }

    [Fact]
    public async Task MissingPart_RemovesOnlyThatPartAfterConsecutiveChecks()
    {
        var fixture = new Fixture();
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        fixture.MissingFirst = true;

        Assert.False((await fixture.ProcessAsync()).Succeeded);
        Assert.Contains(fixture.Vectors.Active, chunk => chunk.PartKey == "file:First");
        Assert.False((await fixture.ProcessAsync()).Succeeded);
        Assert.Equal(["file:Second", "record"], fixture.Vectors.Parts());
        Assert.Null(await fixture.States.GetAsync(fixture.Scope, fixture.Mapping.TableName, "44", "file:First"));
        Assert.NotNull(await fixture.States.GetAsync(fixture.Scope, fixture.Mapping.TableName, "44", "file:Second"));
    }

    [Fact]
    public async Task UnexpectedNotModifiedAfterMetadataChange_FailsInsteadOfMarkingMissingPartIndexed()
    {
        var fixture = new Fixture();
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        fixture.Record["Title"] = "Changed";
        fixture.ForceNotModified = true;

        var result = await fixture.ProcessAsync();

        Assert.False(result.Succeeded);
        Assert.Contains("304", result.Error);
        Assert.Equal(["record"], fixture.Vectors.Parts());
    }

    [Fact]
    public async Task KeylessRecord_IndexesFilePartsAndCleansUpAfterTheRecordDisappears()
    {
        var fixture = new Fixture(keyless: true);
        fixture.Keyless.Payload = JsonSerializer.Serialize(fixture.Record);

        Assert.True((await fixture.ProcessAsync()).Succeeded);
        Assert.Equal(["file:First", "file:Second", "record"], fixture.Vectors.Parts());

        fixture.Keyless.Payload = null;
        Assert.True((await fixture.ProcessAsync()).Succeeded);
        Assert.Empty(fixture.Vectors.Active);
        Assert.Null(await fixture.States.GetAsync(fixture.Scope, fixture.Mapping.TableName, "44", "file:First"));
        Assert.Null(await fixture.States.GetAsync(fixture.Scope, fixture.Mapping.TableName, "44", "file:Second"));
    }

    private sealed class Fixture
    {
        private readonly SqlRecordIngestionPipeline _pipeline;

        public Fixture(bool keyless = false)
        {
            Mapping = new IngestionSourceMapping
            {
                TableName = "dbo.Cases", SchemaName = "dbo", ObjectName = "Cases", KeyColumn = "Id", SourceColumn = "record",
                IsKeylessRecord = keyless, ContentKind = IngestionContentKind.SqlRecord, CitationLabelTemplate = "{Title} {FileName}",
                RecordHeaderTemplate = "Case {Title}", RecordColumns = ["Body"], RecordMetadataColumns = ["Title"],
                RecordFileColumns = [new() { Column = "First", FileSource = "files" }, new() { Column = "Second", FileSource = "files" }],
            };
            var options = Options.Create(new IngestionOptions
            {
                FileSources = new(StringComparer.OrdinalIgnoreCase)
                {
                    ["files"] = new FileSourceOptions { BaseUrl = "https://files.test/" },
                },
            });
            var handler = new FileDownloaderTests.RoutingHandler(Respond);
            var embedder = new ChunkEmbedder(new TextChunker(500, 0), Embeddings, Vectors);
            var files = new FileLinkIngestionPipeline(
                new FileLinkIngestionPipelineTests.FakeSqlRepository(), TestDocumentParserResolver.Create(), embedder,
                new FileLinkIngestionPipelineTests.FakeSyncStateStore(Mapping), Statuses, new FileSourceRegistry(options),
                new FileDownloader(new FileDownloaderTests.SingleClientFactory(handler), options), options,
                NullLogger<FileLinkIngestionPipeline>.Instance, recordFileStates: States);
            _pipeline = new SqlRecordIngestionPipeline(new Reader(Record), new HtmlDocumentParser(), embedder, Statuses,
                keylessStore: Keyless, filePipeline: files, fileStates: States, options: options);
        }

        public Dictionary<string, string?> Record { get; } = new()
        {
            ["Body"] = "Record body", ["Title"] = "Original", ["First"] = "first.txt", ["Second"] = "second.txt",
        };

        public IngestionSourceMapping Mapping { get; }

        public string Scope => IngestionSourceIdentity.GetScope(Mapping);
        public KeylessStore Keyless { get; } = new();
        public PartStates States { get; } = new();
        public VectorStore Vectors { get; } = new();
        public Embedder Embeddings { get; } = new();
        public FileLinkIngestionPipelineTests.RecordingStatusStore Statuses { get; } = new();
        public List<(string Name, string? ETag)> Requests { get; } = [];
        public bool FailSecond { get; set; }
        public bool MissingFirst { get; set; }
        public bool ForceNotModified { get; set; }

        public Task<IngestionProcessingResult> ProcessAsync(
            string version = "1", IngestionWorkOperation operation = IngestionWorkOperation.Upsert) =>
            _pipeline.ProcessQueuedAsync(Mapping, new IngestionWorkItem
            {
                MappingId = Mapping.TableName, SourceKey = "44", SourceVersion = version, Operation = operation,
            });

        private HttpResponseMessage Respond(HttpRequestMessage request)
        {
            var name = request.RequestUri!.Segments[^1];
            var etag = request.Headers.IfNoneMatch.SingleOrDefault()?.ToString();
            Requests.Add((name, etag));
            if (name == "second.txt" && FailSecond) return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (name == "first.txt" && MissingFirst) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (ForceNotModified) return new HttpResponseMessage(HttpStatusCode.NotModified);
            if (etag == "\"v1\"") return new HttpResponseMessage(HttpStatusCode.NotModified);
            var text = name switch
            {
                "first.txt" => "First file content",
                "second.txt" => "Second file content",
                _ => "Replacement file content",
            };
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(text)) };
            response.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
            return response;
        }
    }

    private sealed class KeylessStore : ISqlKeylessRecordStore
    {
        public string? Payload { get; set; }
        public Task<string?> GetAsync(string table, string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(Payload);
        public Task SaveAsync(string table, string key, string payload, Guid scanId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetMissingKeysAsync(string table, Guid scanId, string? after, int pageSize, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task RemoveMissingAsync(string table, Guid scanId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Reader(Dictionary<string, string?> record) : ISqlRecordReader
    {
        public Task ValidateFileColumnsAsync(string schema, string table, IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
        public Task<IReadOnlyDictionary<string, string?>?> ReadAsync(string schema, string table, IReadOnlyDictionary<string, string> keyValues,
            IReadOnlyList<string> columns, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, string?>?>(record);
        public IAsyncEnumerable<IReadOnlyDictionary<string, string?>> ScanKeylessAsync(string schema, string table,
            IReadOnlyList<string> columns, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class PartStates : ISqlRecordFileStateStore
    {
        private readonly Dictionary<(string Scope, string Table, string Row, string Part), SqlRecordFileState> _states = [];
        public Task<SqlRecordFileState?> GetAsync(string mappingScope, string tableName, string rowKey, string partKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_states.GetValueOrDefault((mappingScope, tableName, rowKey, partKey)));
        public Task SaveAsync(SqlRecordFileState state, CancellationToken cancellationToken = default)
        {
            _states[(state.MappingScope, state.TableName, state.RowKey, state.PartKey)] = state;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<string>> GetDueRecordKeysAsync(string mappingScope, string tableName, DateTimeOffset checkedBeforeUtc, int maxCount, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(_states.Values.Where(state => state.MappingScope == mappingScope && state.TableName == tableName &&
                (state.LastCheckedUtc is null || state.LastCheckedUtc < checkedBeforeUtc)).Take(maxCount).Select(state => state.RowKey).Distinct().ToArray());
        public Task DeletePartAsync(string mappingScope, string tableName, string rowKey, string partKey, CancellationToken cancellationToken = default)
        {
            _states.Remove((mappingScope, tableName, rowKey, partKey));
            return Task.CompletedTask;
        }
        public Task DeleteRecordAsync(string mappingScope, string tableName, string rowKey, CancellationToken cancellationToken = default)
        {
            foreach (var key in _states.Keys.Where(key => key.Scope == mappingScope && key.Table == tableName && key.Row == rowKey).ToArray())
                _states.Remove(key);
            return Task.CompletedTask;
        }
    }

    internal sealed class Embedder : ITextEmbedder
    {
        public List<string> Texts { get; } = [];
        public Task<IReadOnlyList<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
        {
            Texts.AddRange(texts);
            return Task.FromResult<IReadOnlyList<float[]>>(texts.Select(_ => new[] { 0.1f, 0.2f }).ToArray());
        }
    }

    internal sealed class VectorStore : IVectorStore
    {
        public List<ChunkMetadata> Active { get; } = [];
        public string[] Parts() => Active.Select(chunk => chunk.PartKey!).Order(StringComparer.Ordinal).ToArray();
        public Task<bool> CheckHealthAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task EnsureCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteCollectionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(float[] queryVector, int topK, VectorSearchFilter? filter = null, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VectorSearchResult>>([]);
        public Task UpsertAsync(IReadOnlyList<ChunkMetadata> chunks, IReadOnlyList<float[]> vectors, CancellationToken cancellationToken = default)
        {
            foreach (var chunk in chunks)
            {
                Active.RemoveAll(old => old.SourceScope == chunk.SourceScope && old.SourceKey == chunk.SourceKey &&
                    old.PartKey == chunk.PartKey && old.ChunkId == chunk.ChunkId);
                Active.Add(chunk);
            }
            return Task.CompletedTask;
        }
        public Task DeleteBySourceAsync(string sourceKey, string? exceptVersion = null, CancellationToken cancellationToken = default,
            string? sourceScope = null, string? partKey = null, string? exceptReplacementToken = null)
        {
            Active.RemoveAll(chunk => chunk.SourceKey == sourceKey && chunk.SourceScope == sourceScope &&
                (partKey is null || chunk.PartKey == partKey) &&
                (exceptVersion is null || chunk.SourceVersion != exceptVersion) &&
                (exceptReplacementToken is null || chunk.ReplacementToken != exceptReplacementToken));
            return Task.CompletedTask;
        }
    }
}
