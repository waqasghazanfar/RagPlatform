using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace LocalRag.Shared;

public static class LocalRagTelemetry
{
    public const string ActivitySourceName = "LocalRag";
    public const string MeterName = "LocalRag";

    private static readonly ActivitySource Source = new(ActivitySourceName, "1.0.0");
    private static readonly Meter InstrumentMeter = new(MeterName, "1.0.0");
    private static readonly ConcurrentDictionary<long, long> ProcessedDocumentBuckets = new();
    private static readonly Histogram<double> ChatDuration = InstrumentMeter.CreateHistogram<double>("localrag.chat.duration", "ms");
    private static readonly Histogram<double> RetrievalDuration = InstrumentMeter.CreateHistogram<double>("localrag.retrieval.duration", "ms");
    private static readonly Counter<long> SqlToolCalls = InstrumentMeter.CreateCounter<long>("localrag.sql.tool_calls", "{call}");
    private static readonly Counter<long> ProcessedDocuments = InstrumentMeter.CreateCounter<long>("localrag.ingestion.documents.processed", "{document}");
    private static readonly Counter<long> FailedDocuments = InstrumentMeter.CreateCounter<long>("localrag.ingestion.documents.failed", "{document}");

    public static ActivitySource ActivitySource => Source;

    public static void RedactHttpUrl(Activity activity, Uri uri)
    {
        var redactedUrl = $"{uri.Scheme}://{uri.Authority}/[redacted]";
        activity.SetTag("url.full", redactedUrl);
        activity.SetTag("url.path", "/[redacted]");
        activity.SetTag("url.query", "[redacted]");
        activity.SetTag("http.url", redactedUrl);
        activity.SetTag("http.target", "/[redacted]");
    }

    public static ObservableGauge<long> DocumentsPerMinute { get; } = InstrumentMeter.CreateObservableGauge<long>(
        "localrag.ingestion.documents_per_minute",
        ObserveDocumentsPerMinute,
        "{document}/min");

    public static void RecordChatDuration(double milliseconds) => ChatDuration.Record(milliseconds);

    public static void RecordRetrievalDuration(double milliseconds) => RetrievalDuration.Record(milliseconds);

    public static void RecordSqlToolCall() => SqlToolCalls.Add(1);

    public static void RecordDocumentProcessed()
    {
        ProcessedDocuments.Add(1);
        var second = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        ProcessedDocumentBuckets.AddOrUpdate(second, 1, static (_, count) => count + 1);
    }

    public static void RecordDocumentFailed() => FailedDocuments.Add(1);

    private static long ObserveDocumentsPerMinute()
    {
        var currentSecond = Stopwatch.GetTimestamp() / Stopwatch.Frequency;
        var firstSecond = currentSecond - 59;
        foreach (var second in ProcessedDocumentBuckets.Keys)
        {
            if (second < firstSecond)
            {
                ProcessedDocumentBuckets.TryRemove(second, out _);
            }
        }

        return ProcessedDocumentBuckets
            .Where(bucket => bucket.Key >= firstSecond && bucket.Key <= currentSecond)
            .Sum(bucket => bucket.Value);
    }
}
