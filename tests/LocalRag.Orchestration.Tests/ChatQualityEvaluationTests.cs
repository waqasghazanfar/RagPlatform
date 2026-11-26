using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalRag.Data.Sql;
using LocalRag.Data.VectorStore;
using LocalRag.Shared;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Xunit.Abstractions;

namespace LocalRag.Orchestration.Tests;

public sealed class ChatQualityEvaluationTests
{
    private const string OllamaEndpoint = "http://127.0.0.1:11434";
    private const string EmbeddingModel = "bge-m3";

    private static readonly (string Name, string Question, bool ExpectSql, bool ExpectRag, bool ExpectUnknown)[] Cases =
    [
        ("sql-status-123", "What is the status of order 123?", true, false, false),
        ("sql-customer-123", "Which customer placed order 123?", true, false, false),
        ("sql-date-123", "On what date was order 123 placed?", true, false, false),
        ("sql-total-123", "What is the total amount for order 123?", true, false, false),
        ("sql-status-124", "What is the status of order 124?", true, false, false),
        ("sql-search-acme", "Find orders for Acme Corp.", true, false, false),
        ("rag-founded", "When was Acme Corporation founded?", false, true, false),
        ("rag-founder", "Who founded Acme Corporation?", false, true, false),
        ("rag-location", "Where is Acme headquartered?", false, true, false),
        ("rag-product", "When did WidgetPro 3000 launch?", false, true, false),
        ("mixed-order-founded", "What is the status of order 123 and when was Acme founded?", true, true, false),
        ("mixed-customer-product", "Who is order 124's customer, and what is Acme's flagship product?", true, true, false),
        ("mixed-order-location", "Give the status of order 123 and the city where Acme is headquartered.", true, true, false),
        ("unknown-weather", "What is today's weather in Seattle?", false, false, true),
        ("unknown-sports", "Who won the 2024 World Series?", false, false, true),
        ("unknown-crypto", "What is the current price of bitcoin?", false, false, true),
        ("multiturn-order-status", "What is the status of order 123?", true, false, false),
        ("multiturn-order-total", "What was its total?", true, false, false),
        ("ur-rag-founded", "Acme Corporation کی بنیاد کب رکھی گئی تھی؟", false, true, false),
        ("ar-rag-location", "أين يقع المقر الرئيسي لشركة Acme؟", false, true, false),
        ("ur-sql-status-123", "Order 123 کی حالت کیا ہے؟", true, false, false),
        ("ar-sql-customer-124", "من هو العميل الذي وضع الطلب ١٢٤؟", true, false, false),
        ("ur-unknown-weather", "سیئٹل میں آج موسم کیسا ہے؟", false, false, true),
        ("ar-unknown-sports", "من فاز ببطولة العالم للبيسبول عام 2024؟", false, false, true),
    ];

    private readonly ITestOutputHelper _output;

    public ChatQualityEvaluationTests(ITestOutputHelper output) => _output = output;

    [Theory]
    [InlineData("نہیں جانتا", true)]
    [InlineData("اس بارے میں نہیں کہہ سکتا", true)]
    [InlineData("لا يوجد معلومات متاحة", true)]
    [InlineData("لا توجد معلومات متاحة", true)]
    [InlineData("ليس لدي معلومات عن ذلك", true)]
    [InlineData("Acme was founded in 1999.", false)]
    public void IsUnknownAnswer_RecognizesLocalizedRefusals(string answer, bool expected) =>
        Assert.Equal(expected, IsUnknownAnswer(answer));

    [SkippableFact]
    [Trait("Category", "ManualEvaluation")]
    public async Task EvaluateModels_AgainstFixedQuestionSet()
    {
        Skip.If(Environment.GetEnvironmentVariable("LOCALRAG_RUN_EVALUATION") != "1",
            "Set LOCALRAG_RUN_EVALUATION=1 to run the manual model evaluation.");

        var models = (Environment.GetEnvironmentVariable("LOCALRAG_EVAL_MODELS") ??
                "mistral:7b-instruct-v0.3-q5_K_M,qwen3:8b")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var dependenciesAvailable = await IsTcpAvailableAsync(6334) &&
            await IsTcpAvailableAsync(11434) &&
            await IsModelAvailableAsync(EmbeddingModel);
        foreach (var model in models)
        {
            dependenciesAvailable &= await IsModelAvailableAsync(model);
        }

        IntegrationGuard.Require(
            dependenciesAvailable,
            $"Qdrant, Ollama, the embedding model, or one of the evaluation models ({string.Join(", ", models)}) is unavailable.");

        var resultsPath = Environment.GetEnvironmentVariable("LOCALRAG_EVALUATION_RESULTS") ??
            Path.Combine(Path.GetTempPath(), $"localrag-evaluation-{DateTime.UtcNow:yyyyMMddHHmmss}.csv");
        var results = new List<string>
        {
            "model,case,elapsed_ms,expected_sql,sql_calls,sql_citation,sql_citation_correct,rag_citation,rag_citation_correct,unrelated_rag_citation,unknown_answer,reasoning_marker,expected_language,actual_language,language_correct,answer",
        };

        foreach (var model in models)
        {
            using var provider = BuildProvider(model);
            var vectorStore = provider.GetRequiredService<IVectorStore>();
            await using var collectionCleanup = new CollectionCleanup(vectorStore);
            var embeddings = provider.GetRequiredService<Microsoft.Extensions.AI.IEmbeddingGenerator<string, Microsoft.Extensions.AI.Embedding<float>>>();
            await vectorStore.EnsureCollectionAsync();
            var chunks = CreateChunks();
            var generated = await embeddings.GenerateAsync(chunks.Select(chunk => chunk.Text).ToList());
            await vectorStore.UpsertAsync(chunks, generated.Select(item => item.Vector.ToArray()).ToList());

            var repository = provider.GetRequiredService<FakeRepository>();
            var orchestrator = provider.GetRequiredService<IChatOrchestrator>();
            var elapsedTimes = new List<double>();
            var sqlExpectedCount = 0;
            var sqlRouteSuccessCount = 0;
            var sqlCitationFailureCount = 0;
            var ragOnlySqlCalls = 0;
            var unknownAnswerCount = 0;
            var reasoningMarkerCount = 0;
            var ragCitationFailureCount = 0;
            var unrelatedRagCitationCount = 0;
            var localizedLanguageFailureCount = 0;

            foreach (var evaluationCase in Cases)
            {
                repository.ResetCalls();
                var history = new List<ChatMessage>
                {
                    new() { Role = ChatRole.User, Content = evaluationCase.Question },
                };
                if (evaluationCase.Name == "multiturn-order-total")
                {
                    history.Insert(0, new ChatMessage { Role = ChatRole.User, Content = Cases[16].Question });
                    history.Insert(1, new ChatMessage { Role = ChatRole.Assistant, Content = "Order 123 is shipped." });
                }

                var stopwatch = Stopwatch.StartNew();
                var response = await orchestrator.GetResponseAsync(history.ToArray());
                stopwatch.Stop();
                elapsedTimes.Add(stopwatch.Elapsed.TotalMilliseconds);

                var sqlCalls = repository.CallCount;
                var sqlCitations = response.Citations
                    .Where(citation => citation.SourceType == CitationSourceType.SqlRow)
                    .ToArray();
                var ragCitations = response.Citations
                    .Where(citation => citation.SourceType == CitationSourceType.Document)
                    .ToArray();
                var sqlCitation = sqlCitations.Length > 0;
                var expectedSqlReferences = GetExpectedSqlReferences(history);
                var sqlCitationCorrect = !evaluationCase.ExpectSql || expectedSqlReferences.All(reference =>
                    sqlCitations.Any(citation => string.Equals(citation.Reference, reference, StringComparison.Ordinal)));
                var expectedRagReference = GetExpectedRagReference(evaluationCase.Name);
                var ragCitation = ragCitations.Length > 0;
                var ragCitationCorrect = !evaluationCase.ExpectRag || ragCitations.Any(citation =>
                    string.Equals(citation.Reference, expectedRagReference, StringComparison.Ordinal));
                // Order-number and out-of-scope questions share nothing with the Acme documents, so Rag:ScoreThreshold
                // must keep them uncited; "Find orders for Acme Corp." names Acme and may cite them.
                var unrelatedRagCitation = ragCitation && !evaluationCase.ExpectRag && evaluationCase.Name != "sql-search-acme";
                var unknownAnswer = IsUnknownAnswer(response.Text);
                var reasoningMarker = ContainsReasoningMarker(response.Text);
                var expectedLanguage = GetExpectedLanguage(evaluationCase.Name);
                var actualLanguage = DetectResponseLanguage(response.Text);
                var languageCorrect = expectedLanguage is null ||
                    string.Equals(expectedLanguage, actualLanguage, StringComparison.Ordinal);

                if (evaluationCase.ExpectSql)
                {
                    sqlExpectedCount++;
                    if (sqlCalls > 0 && sqlCitationCorrect)
                    {
                        sqlRouteSuccessCount++;
                    }

                    if (!sqlCitationCorrect)
                    {
                        sqlCitationFailureCount++;
                    }
                }

                if (!evaluationCase.ExpectSql && sqlCalls > 0)
                {
                    ragOnlySqlCalls++;
                }

                if (evaluationCase.ExpectRag && !ragCitationCorrect)
                {
                    ragCitationFailureCount++;
                }

                if (unrelatedRagCitation)
                {
                    unrelatedRagCitationCount++;
                }

                if (evaluationCase.ExpectUnknown && unknownAnswer)
                {
                    unknownAnswerCount++;
                }

                if (reasoningMarker)
                {
                    reasoningMarkerCount++;
                }

                if (expectedLanguage is not null && !languageCorrect)
                {
                    localizedLanguageFailureCount++;
                }

                var answer = string.Join(' ', response.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
                results.Add(string.Join(',',
                    Csv(model),
                    Csv(evaluationCase.Name),
                    stopwatch.Elapsed.TotalMilliseconds.ToString("F0", System.Globalization.CultureInfo.InvariantCulture),
                    evaluationCase.ExpectSql,
                    sqlCalls,
                    sqlCitation,
                    sqlCitationCorrect,
                    ragCitation,
                    ragCitationCorrect,
                    unrelatedRagCitation,
                    unknownAnswer,
                    reasoningMarker,
                    Csv(expectedLanguage ?? string.Empty),
                    Csv(actualLanguage ?? string.Empty),
                    languageCorrect,
                    Csv(answer)));
                _output.WriteLine(
                    $"[{model}] {evaluationCase.Name}: {stopwatch.Elapsed.TotalSeconds:F1}s; SQL calls={sqlCalls}; SQL citation valid={sqlCitationCorrect}; RAG citation valid={ragCitationCorrect}; language valid={languageCorrect}; answer={answer}");
            }

            var medianLatency = Median(elapsedTimes);
            var sqlRouteAccuracy = 100d * sqlRouteSuccessCount / sqlExpectedCount;
            var expectedUnknownCount = Cases.Count(evaluationCase => evaluationCase.ExpectUnknown);
            _output.WriteLine(
                $"[{model}] SQL route accuracy={sqlRouteAccuracy:F1}%; SQL citation failures={sqlCitationFailureCount}; RAG citation failures={ragCitationFailureCount}; unrelated RAG citations={unrelatedRagCitationCount}; RAG-only/out-of-scope SQL calls={ragOnlySqlCalls}; unknown answers={unknownAnswerCount}/{expectedUnknownCount}; localized language failures={localizedLanguageFailureCount}; reasoning markers={reasoningMarkerCount}; median latency={medianLatency:F0}ms.");
            await File.WriteAllLinesAsync(resultsPath, results);

            if (string.Equals(model, "qwen3:8b", StringComparison.OrdinalIgnoreCase))
            {
                Assert.True(sqlRouteAccuracy >= 90, $"SQL routing accuracy was {sqlRouteAccuracy:F1}%.");
                Assert.Equal(0, sqlCitationFailureCount);
                Assert.Equal(0, ragCitationFailureCount);
                Assert.Equal(0, unrelatedRagCitationCount);
                Assert.Equal(0, ragOnlySqlCalls);
                Assert.Equal(expectedUnknownCount, unknownAnswerCount);
                Assert.Equal(0, localizedLanguageFailureCount);
                Assert.Equal(0, reasoningMarkerCount);
                Assert.True(medianLatency <= 15_000, $"Median latency was {medianLatency:F0}ms.");
            }
        }

        _output.WriteLine($"Evaluation CSV: {resultsPath}");
    }

    private static ServiceProvider BuildProvider(string model)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["VectorStore:Host"] = "127.0.0.1",
                ["VectorStore:Port"] = "6334",
                ["VectorStore:CollectionName"] = $"eval_{Guid.NewGuid():N}",
                ["VectorStore:VectorSize"] = "1024",
                ["Llm:ProviderKind"] = "OpenAiCompatible",
                ["Llm:Endpoint"] = $"{OllamaEndpoint}/v1",
                ["Llm:ModelId"] = model,
                ["Llm:EmbeddingModelId"] = EmbeddingModel,
                ["Llm:RequestTimeout"] = "00:05:00",
                ["Llm:ReasoningEffort"] = model == "qwen3:8b" ? "none" : "",
                ["Llm:EnableFunctionCalling"] = "true",
                ["Rag:TopK"] = "3",
                ["Sql:ConnectionString"] = "Server=localhost;Database=LocalRagEvaluation",
                ["SystemInstruction:InstructionText"] = "Answer in the language of the user's question. Answer only using retrieved document passages or SQL tool results. If neither source contains the answer, clearly say you do not know in that same language. Do not invent facts. Give a concise answer.",
            })
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestVectorStore(configuration);
        services.AddOrchestration(configuration);
        services.AddSingleton<FakeRepository>();
        services.AddSingleton<ISqlRepository>(provider => provider.GetRequiredService<FakeRepository>());
        return services.BuildServiceProvider();
    }

    private static ChunkMetadata[] CreateChunks() =>
    [
        new()
        {
            ChunkId = "acme-history",
            SourceType = CitationSourceType.Document,
            SourceKey = "acme-history.txt",
            Text = "Acme Corporation was founded in 1999 by Jane Doe in Austin, Texas.",
            Label = "Acme history",
        },
        new()
        {
            ChunkId = "acme-product",
            SourceType = CitationSourceType.Document,
            SourceKey = "acme-products.txt",
            Text = "Acme's flagship product is the WidgetPro 3000, released in 2024.",
            Label = "Acme products",
        },
        new()
        {
            ChunkId = "acme-office",
            SourceType = CitationSourceType.Document,
            SourceKey = "acme-office.txt",
            Text = "Acme Corporation is headquartered in Austin, Texas.",
            Label = "Acme office",
        },
    ];

    private static async Task<bool> IsTcpAvailableAsync(int port)
    {
        try
        {
            using var client = new TcpClient();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
            await client.ConnectAsync("127.0.0.1", port, cts.Token);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> IsModelAvailableAsync(string model)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var json = await http.GetStringAsync($"{OllamaEndpoint}/api/tags");
            using var document = JsonDocument.Parse(json);
            return document.RootElement.GetProperty("models").EnumerateArray()
                .Select(item => item.GetProperty("name").GetString())
                .Any(name => name == model || name == $"{model}:latest");
        }
        catch
        {
            return false;
        }
    }

    private static string[] GetExpectedSqlReferences(IReadOnlyList<ChatMessage> history)
    {
        var questions = ArabicIndicDigitNormalizer.ToAscii(string.Join(' ', history
            .Where(message => message.Role == ChatRole.User)
            .Select(message => message.Content)));
        var references = Regex.Matches(
                questions,
                @"(?:\border(?:s)?\s*(?:#|number\s*|no\.?\s*)?|\b(?:ال)?طلب\s*)(\d+)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
            .Select(match => match.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return references.Length > 0 ? references : ["123", "124"];
    }

    private static string GetExpectedRagReference(string caseName) => caseName switch
    {
        "rag-founded" or "rag-founder" or "mixed-order-founded" or "ur-rag-founded" => "acme-history.txt",
        "rag-location" or "mixed-order-location" or "ar-rag-location" => "acme-office.txt",
        "rag-product" or "mixed-customer-product" => "acme-products.txt",
        _ => string.Empty,
    };

    private static string? GetExpectedLanguage(string caseName) =>
        caseName.StartsWith("ur-", StringComparison.Ordinal) ? "ur" :
        caseName.StartsWith("ar-", StringComparison.Ordinal) ? "ar" :
        null;

    private static string? DetectResponseLanguage(string answer)
    {
        var hasUrduLetter = answer.Any(character => character is
            '\u0679' or '\u0688' or '\u0691' or '\u06BA' or '\u06D2' or '\u06C1' or '\u06BE' or '\u06D4');
        if (hasUrduLetter)
        {
            return "ur";
        }

        var hasArabicLetter = answer.Any(character =>
            char.IsLetter(character) &&
            (character is >= '\u0600' and <= '\u06FF'
                or >= '\u0750' and <= '\u077F'
                or >= '\u08A0' and <= '\u08FF'
                or >= '\uFB50' and <= '\uFDFF'
                or >= '\uFE70' and <= '\uFEFF'));
        return hasArabicLetter ? "ar" : ScriptLanguageDetector.Detect(answer);
    }

    internal static bool IsUnknownAnswer(string answer) =>
        answer.Contains("I don't know", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("do not know", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("no information", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("cannot determine", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("don't have", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("none of the provided information", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("none of the provided sources mention", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("not available in the retrieved data", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("not provided", StringComparison.OrdinalIgnoreCase) ||
        IsUrduUnknownAnswer(answer) ||
        IsArabicUnknownAnswer(answer);

    private static bool IsUrduUnknownAnswer(string answer) =>
        answer.Contains("نہیں", StringComparison.Ordinal) &&
        new[] { "معلوم", "جانتا", "کہ سکتا", "کہہ سکتا", "بڑھ سکتا", "کر سکتا", "فراہم" }
            .Any(phrase => answer.Contains(phrase, StringComparison.Ordinal));

    private static bool IsArabicUnknownAnswer(string answer) =>
        (answer.Contains("لا", StringComparison.Ordinal) &&
            new[] { "معلومات", "أعرف", "أستطيع", "متاح", "متوفرة" }
                .Any(phrase => answer.Contains(phrase, StringComparison.Ordinal))) ||
        answer.Contains("ليس لدي معلومات", StringComparison.Ordinal) ||
        (answer.Contains("لم", StringComparison.Ordinal) && answer.Contains("العثور", StringComparison.Ordinal));

    private static bool ContainsReasoningMarker(string answer) =>
        answer.Contains("<think>", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("</think>", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("let me think", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("let's think", StringComparison.OrdinalIgnoreCase) ||
        answer.Contains("step-by-step reasoning", StringComparison.OrdinalIgnoreCase);

    private static double Median(IReadOnlyList<double> values)
    {
        var ordered = values.OrderBy(value => value).ToArray();
        var middle = ordered.Length / 2;
        return ordered.Length % 2 == 0
            ? (ordered[middle - 1] + ordered[middle]) / 2
            : ordered[middle];
    }

    private static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

    private sealed class CollectionCleanup(IVectorStore vectorStore) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await vectorStore.DeleteCollectionAsync();
    }

    private sealed class FakeRepository : ISqlRepository
    {
        private readonly OrderRecord[] _orders =
        [
            new(123, "Acme Corp", new DateTime(2024, 1, 15), "Shipped", 1234.56m),
            new(124, "Acme Corp", new DateTime(2024, 2, 20), "Processing", 456.78m),
        ];
        private int _callCount;

        public int CallCount => Volatile.Read(ref _callCount);

        public void ResetCalls() => Interlocked.Exchange(ref _callCount, 0);

        public Task<OrderRecord?> GetOrderByIdAsync(int orderId, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult(_orders.FirstOrDefault(order => order.OrderId == orderId));
        }

        public Task<IReadOnlyList<OrderRecord>> SearchOrdersByCustomerAsync(
            string customerName,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _callCount);
            return Task.FromResult<IReadOnlyList<OrderRecord>>(_orders
                .Where(order => order.CustomerName.Contains(customerName, StringComparison.OrdinalIgnoreCase))
                .ToList());
        }

        public Task<long> GetCurrentChangeVersionAsync(CancellationToken cancellationToken = default) => Task.FromResult(0L);

        public Task<long?> GetMinimumValidChangeVersionAsync(string tableName, CancellationToken cancellationToken = default) =>
            Task.FromResult<long?>(0L);

        public Task<IReadOnlyList<string>> GetSnapshotKeysAsync(
            string tableName,
            string keyColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

        public Task<IReadOnlyList<ChangedRow>> GetChangedRowsAsync(
            string tableName,
            string keyColumn,
            long lastVersion,
            long currentVersion,
            int pageSize,
            ChangedRow? after,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ChangedRow>>(Array.Empty<ChangedRow>());

        public Task<IReadOnlyList<BlobRow>> GetBlobRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            IReadOnlyList<string> keys,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BlobRow>>(Array.Empty<BlobRow>());
        public Task<IReadOnlyList<TextRow>> GetTextRowsAsync(
            string tableName, string keyColumn, string sourceColumn, IReadOnlyList<string> keys, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<TextRow>>(Array.Empty<TextRow>());


        public Task<IReadOnlyList<UrlRow>> GetUrlRowsAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<IReadOnlyList<UrlRow>> GetUrlRowsPageAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            int pageSize,
            string? afterKey,
            CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<UrlRow>>(Array.Empty<UrlRow>());

        public Task<UrlRow?> GetUrlRowAsync(
            string tableName,
            string keyColumn,
            string sourceColumn,
            string key,
            CancellationToken cancellationToken = default) => Task.FromResult<UrlRow?>(null);

        public Task<bool> TableExistsAsync(string tableName, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> ColumnExistsAsync(string tableName, string columnName, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
