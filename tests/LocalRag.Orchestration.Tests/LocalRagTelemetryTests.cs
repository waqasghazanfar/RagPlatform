using System.Diagnostics;
using System.Diagnostics.Metrics;
using LocalRag.Shared;
using Xunit;

namespace LocalRag.Orchestration.Tests;

public sealed class LocalRagTelemetryTests
{
    [Fact]
    public void RedactHttpUrl_RemovesRequestPathAndQuery()
    {
        using var activity = new Activity("http.client").Start();

        LocalRagTelemetry.RedactHttpUrl(activity, new Uri("https://example.test/private/path?token=secret"));

        Assert.Equal("https://example.test/[redacted]", activity.GetTagItem("url.full"));
        Assert.Equal("/[redacted]", activity.GetTagItem("url.path"));
        Assert.Equal("[redacted]", activity.GetTagItem("url.query"));
        Assert.Equal("https://example.test/[redacted]", activity.GetTagItem("http.url"));
        Assert.Equal("/[redacted]", activity.GetTagItem("http.target"));
    }

    [Fact]
    public void CustomMetrics_ExposeChatRetrievalSqlAndDocumentMeasurements()
    {
        var doubleMeasurements = new List<(string Name, double Value)>();
        var longMeasurements = new List<(string Name, long Value)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (instrument.Meter.Name == LocalRagTelemetry.MeterName)
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<double>((instrument, measurement, _, _) =>
            doubleMeasurements.Add((instrument.Name, measurement)));
        listener.SetMeasurementEventCallback<long>((instrument, measurement, _, _) =>
            longMeasurements.Add((instrument.Name, measurement)));
        listener.Start();

        LocalRagTelemetry.RecordChatDuration(12.5);
        LocalRagTelemetry.RecordRetrievalDuration(3.5);
        LocalRagTelemetry.RecordSqlToolCall();
        LocalRagTelemetry.RecordDocumentProcessed();
        LocalRagTelemetry.RecordDocumentFailed();
        listener.RecordObservableInstruments();

        Assert.Contains(("localrag.chat.duration", 12.5), doubleMeasurements);
        Assert.Contains(("localrag.retrieval.duration", 3.5), doubleMeasurements);
        Assert.Contains(("localrag.sql.tool_calls", 1L), longMeasurements);
        Assert.Contains(("localrag.ingestion.documents.processed", 1L), longMeasurements);
        Assert.Contains(("localrag.ingestion.documents.failed", 1L), longMeasurements);
        Assert.Contains(longMeasurements, measurement =>
            measurement.Name == "localrag.ingestion.documents_per_minute" && measurement.Value >= 1);
    }
}
