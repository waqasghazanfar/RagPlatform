using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LocalRag.Plugins.Rag;
using Xunit;
using Xunit.Abstractions;

namespace LocalRag.Orchestration.Tests;

/// <summary>
/// ML.0 spike: measures English, Urdu, Arabic and cross-language retrieval for candidate
/// embedding models against the self-made set in <c>Fixtures/multilingual-retrieval-set.json</c>.
/// Opt-in with <c>LOCALRAG_RUN_EMBEDDING_EVALUATION=1</c>; see <c>scripts/013-run-embedding-evaluation.ps1</c>.
/// </summary>
public sealed class EmbeddingLanguageEvaluationTests
{
    private const string DefaultModels = "nomic-embed-text,qwen3-embedding:0.6b,bge-m3";

    // The model selected by ML.0 (2026-11-26); the Gate ML recall targets are asserted for it.
    private const string ChosenModel = "bge-m3";
    private const double LanguageRecallTarget = 0.8;
    private const double CrossLanguageRecallTarget = 0.7;
    private const double OffTopicRejectionTarget = 0.8;

    // Each model's recommended retrieval prefixes (query, document).
    private static readonly Dictionary<string, (string Query, string Document)> Prefixes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["nomic-embed-text"] = ("search_query: ", "search_document: "),
        ["qwen3-embedding:0.6b"] = ("Instruct: Given a question, retrieve the passage that answers it\nQuery: ", ""),
        ["bge-m3"] = ("", ""),
    };

    private readonly ITestOutputHelper _output;

    public EmbeddingLanguageEvaluationTests(ITestOutputHelper output) => _output = output;

    [SkippableFact]
    [Trait("Category", "ManualEvaluation")]
    public async Task EvaluateEmbeddingModels_OnEnglishUrduArabicSet()
    {
        Skip.If(Environment.GetEnvironmentVariable("LOCALRAG_RUN_EMBEDDING_EVALUATION") != "1",
            "Set LOCALRAG_RUN_EMBEDDING_EVALUATION=1 to run the multilingual embedding evaluation.");

        var endpoint = (Environment.GetEnvironmentVariable("LOCALRAG_OLLAMA_ENDPOINT") ?? "http://127.0.0.1:11434").TrimEnd('/');
        var models = (Environment.GetEnvironmentVariable("LOCALRAG_EMBEDDING_EVAL_MODELS") ?? DefaultModels)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var gateModel = Environment.GetEnvironmentVariable("LOCALRAG_EMBEDDING_EVAL_GATE_MODEL") ?? ChosenModel;
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        var installed = await GetInstalledModelsAsync(http, endpoint);
        IntegrationGuard.Require(
            installed is not null && models.All(model => installed.Contains(model) || installed.Contains($"{model}:latest")),
            $"Ollama at '{endpoint}' or one of the models ({string.Join(", ", models)}) is unavailable.");

        var set = await LoadSetAsync();
        var documentIndex = set.Documents.Select((document, index) => (document.Id, index)).ToDictionary(item => item.Id, item => item.index);
        var resultsPath = Environment.GetEnvironmentVariable("LOCALRAG_EMBEDDING_EVALUATION_RESULTS") ??
            Path.Combine(Path.GetTempPath(), $"localrag-embedding-evaluation-{DateTime.UtcNow:yyyyMMddHHmmss}.csv");
        var csv = new List<string> { "model,question,category,rank,top1,score" };
        // Only the gate model is calibrated for this threshold; other models' rows are informational.
        var threshold = double.Parse(
            Environment.GetEnvironmentVariable("LOCALRAG_EMBEDDING_EVAL_SCORE_THRESHOLD") ??
                RagPluginOptions.DefaultScoreThreshold.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);

        foreach (var model in models)
        {
            var (queryPrefix, documentPrefix) = Prefixes.TryGetValue(model, out var prefixes) ? prefixes : ("", "");
            await EmbedAsync(http, endpoint, model, ["warm-up"]);

            var documentVectors = new float[set.Documents.Count][];
            var languageSummaries = new List<string>();
            foreach (var language in set.Documents.Select(document => document.Lang).Distinct())
            {
                var documents = set.Documents.Where(document => document.Lang == language).ToArray();
                var stopwatch = Stopwatch.StartNew();
                var response = await EmbedAsync(http, endpoint, model, documents.Select(document => documentPrefix + document.Text).ToArray());
                stopwatch.Stop();
                for (var i = 0; i < documents.Length; i++)
                {
                    documentVectors[documentIndex[documents[i].Id]] = response.Embeddings[i];
                }

                var prefixTokens = string.IsNullOrEmpty(documentPrefix)
                    ? 0
                    : (await EmbedAsync(http, endpoint, model, [documentPrefix.Trim()])).PromptEvalCount * documents.Length;
                var words = documents.Sum(document => document.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);
                languageSummaries.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{language}: {(double)(response.PromptEvalCount - prefixTokens) / words:F2} tokens/word, {stopwatch.Elapsed.TotalMilliseconds / documents.Length:F0} ms/document"));
            }

            var queries = await EmbedAsync(http, endpoint, model, set.Questions.Select(question => queryPrefix + question.Text).ToArray());
            var scores = new List<(string Category, int Rank, double Score)>();
            for (var q = 0; q < set.Questions.Count; q++)
            {
                var question = set.Questions[q];
                var ranking = documentVectors
                    .Select((vector, index) => (index, score: Cosine(queries.Embeddings[q], vector)))
                    .OrderByDescending(item => item.score)
                    .ToList();
                var rank = ranking.FindIndex(item => item.index == documentIndex[question.Target]) + 1;
                var targetScore = ranking[rank - 1].score;
                var targetLanguage = set.Documents[documentIndex[question.Target]].Lang;
                var category = question.Lang == targetLanguage ? $"same-{question.Lang}" : $"cross-{question.Lang}-{targetLanguage}";
                scores.Add((category, rank, targetScore));
                csv.Add(string.Join(',', model, question.Id, category, rank, set.Documents[ranking[0].index].Id,
                    targetScore.ToString("F3", CultureInfo.InvariantCulture)));
            }

            _output.WriteLine($"[{model}] dimensions={queries.Embeddings[0].Length}; {string.Join("; ", languageSummaries)}");
            var groups = scores.GroupBy(score => score.Category).OrderBy(group => group.Key, StringComparer.Ordinal).ToList();
            groups.Add(scores.Where(score => score.Category.StartsWith("cross-", StringComparison.Ordinal)).GroupBy(_ => "cross-all").Single());
            var recallAtFive = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var group in groups)
            {
                var ranks = group.Select(score => score.Rank).ToArray();
                // A passage below the RAG score threshold never reaches the model, so recall counts only kept hits.
                recallAtFive[group.Key] = group.Count(score => score.Rank <= 5 && score.Score >= threshold) / (double)ranks.Length;
                _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"[{model}] {group.Key,-14} n={ranks.Length,2} recall@1={ranks.Count(rank => rank == 1) / (double)ranks.Length:F2} recall@5={ranks.Count(rank => rank <= 5) / (double)ranks.Length:F2} recall@5(>={threshold:F2})={recallAtFive[group.Key]:F2} MRR={ranks.Average(rank => 1d / rank):F2} min-target-score={group.Min(score => score.Score):F3}"));
            }

            var offTopicQueries = await EmbedAsync(http, endpoint, model, set.OffTopic.Select(question => queryPrefix + question.Text).ToArray());
            var offTopicBest = new List<double>();
            for (var q = 0; q < set.OffTopic.Count; q++)
            {
                var (bestIndex, bestScore) = documentVectors
                    .Select((vector, index) => (index, score: Cosine(offTopicQueries.Embeddings[q], vector)))
                    .MaxBy(item => item.score);
                offTopicBest.Add(bestScore);
                csv.Add(string.Join(',', model, set.OffTopic[q].Id, "off-topic", 0, set.Documents[bestIndex].Id,
                    bestScore.ToString("F3", CultureInfo.InvariantCulture)));
            }

            var offTopicRejection = offTopicBest.Count(score => score < threshold) / (double)offTopicBest.Count;
            _output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"[{model}] off-topic      n={offTopicBest.Count,2} rejected(<{threshold:F2})={offTopicRejection:F2} max-best-score={offTopicBest.Max():F3}"));

            if (string.Equals(model, gateModel, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var language in new[] { "en", "ur", "ar" })
                {
                    Assert.True(recallAtFive[$"same-{language}"] >= LanguageRecallTarget,
                        $"{model} recall@5 above the {threshold:F2} score threshold for {language} was {recallAtFive[$"same-{language}"]:F2}.");
                }

                Assert.True(recallAtFive["cross-all"] >= CrossLanguageRecallTarget,
                    $"{model} cross-language recall@5 above the {threshold:F2} score threshold was {recallAtFive["cross-all"]:F2}.");
                Assert.True(offTopicRejection >= OffTopicRejectionTarget,
                    $"{model} rejected only {offTopicRejection:F2} of off-topic questions at the {threshold:F2} score threshold.");
            }
        }

        await File.WriteAllLinesAsync(resultsPath, csv);
        _output.WriteLine($"Per-question results: {resultsPath}");
    }

    private static async Task<EvaluationSet> LoadSetAsync()
    {
        await using var stream = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Fixtures", "multilingual-retrieval-set.json"));
        var set = await JsonSerializer.DeserializeAsync<EvaluationSet>(stream, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        return set ?? throw new InvalidOperationException("The evaluation set is empty.");
    }

    private static async Task<HashSet<string>?> GetInstalledModelsAsync(HttpClient http, string endpoint)
    {
        try
        {
            using var document = JsonDocument.Parse(await http.GetStringAsync($"{endpoint}/api/tags"));
            return document.RootElement.GetProperty("models").EnumerateArray()
                .Select(model => model.GetProperty("name").GetString()!)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (TaskCanceledException)
        {
            return null;
        }
    }

    private static async Task<EmbedResponse> EmbedAsync(HttpClient http, string endpoint, string model, IReadOnlyList<string> input)
    {
        using var response = await http.PostAsJsonAsync($"{endpoint}/api/embed", new { model, input });
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<EmbedResponse>()
            ?? throw new InvalidOperationException($"Ollama returned no embeddings for '{model}'.");
    }

    private static double Cosine(float[] left, float[] right)
    {
        double dot = 0, leftNorm = 0, rightNorm = 0;
        for (var i = 0; i < left.Length; i++)
        {
            dot += left[i] * right[i];
            leftNorm += left[i] * left[i];
            rightNorm += right[i] * right[i];
        }

        return dot / (Math.Sqrt(leftNorm) * Math.Sqrt(rightNorm));
    }

    private sealed record EvaluationSet(
        IReadOnlyList<EvaluationText> Documents,
        IReadOnlyList<EvaluationQuestion> Questions,
        IReadOnlyList<EvaluationText> OffTopic);

    private sealed record EvaluationText(string Id, string Lang, string Text);

    private sealed record EvaluationQuestion(string Id, string Lang, string Target, string Text);

    private sealed record EmbedResponse(
        [property: JsonPropertyName("embeddings")] float[][] Embeddings,
        [property: JsonPropertyName("prompt_eval_count")] int PromptEvalCount);
}
