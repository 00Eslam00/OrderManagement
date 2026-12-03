using System.Collections.Concurrent;
using System.Diagnostics;
using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace BuildingBlocks.Application.Tests;

public sealed class MessagingTelemetryTests : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly ConcurrentBag<Activity> _stopped = [];

    public MessagingTelemetryTests()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == MessagingTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _stopped.Add,
        };
        ActivitySource.AddActivityListener(_listener);
    }

    public void Dispose() => _listener.Dispose();

    private static string NewTraceParent(out ActivityTraceId traceId, out ActivitySpanId spanId)
    {
        traceId = ActivityTraceId.CreateRandom();
        spanId = ActivitySpanId.CreateRandom();
        return $"00-{traceId}-{spanId}-01";
    }

    [Fact]
    public void Processing_continues_the_trace_that_sent_the_message()
    {
        var traceParent = NewTraceParent(out var traceId, out var spanId);
        var messageId = Guid.NewGuid();

        using (var activity = MessagingTelemetry.StartProcess("rabbitmq", "payment", "payment.authorize-payment.v1", messageId, traceParent))
        {
            activity.ShouldNotBeNull();
            activity.Kind.ShouldBe(ActivityKind.Consumer);
            activity.TraceId.ShouldBe(traceId);
            activity.ParentSpanId.ShouldBe(spanId);
            activity.DisplayName.ShouldBe("process payment.authorize-payment.v1");
            activity.GetTagItem("messaging.system").ShouldBe("rabbitmq");
            activity.GetTagItem("messaging.operation.type").ShouldBe("process");
            activity.GetTagItem("messaging.destination.name").ShouldBe("payment");
            activity.GetTagItem("messaging.message.id").ShouldBe(messageId.ToString());
        }
    }

    [Fact]
    public void Processing_ignores_the_ambient_activity_of_the_consumer_loop()
    {
        var traceParent = NewTraceParent(out var traceId, out _);
        using var ambient = new Activity("consumer-loop").Start();

        using var activity = MessagingTelemetry.StartProcess("kafka", "order-events", "ordering.order-placed.v1", Guid.NewGuid(), traceParent);

        activity!.TraceId.ShouldBe(traceId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-traceparent")]
    public void A_message_without_a_usable_traceparent_starts_a_new_trace(string? traceParent)
    {
        using var activity = MessagingTelemetry.StartProcess("rabbitmq", "payment", "x.y.v1", Guid.NewGuid(), traceParent);

        activity.ShouldNotBeNull();
        activity.ParentSpanId.ShouldBe(default);
    }

    [Fact]
    public void Sending_is_a_producer_span_under_the_trace_that_wrote_the_outbox_row()
    {
        var traceParent = NewTraceParent(out var traceId, out var spanId);

        using var activity = MessagingTelemetry.StartSend("kafka", "order-events", "ordering.order-placed.v1", Guid.NewGuid(), traceParent);

        activity!.Kind.ShouldBe(ActivityKind.Producer);
        activity.TraceId.ShouldBe(traceId);
        activity.ParentSpanId.ShouldBe(spanId);
        activity.DisplayName.ShouldBe("send ordering.order-placed.v1");
        activity.GetTagItem("messaging.operation.type").ShouldBe("send");
    }

    [Fact]
    public void The_traceparent_to_send_is_the_producer_span_so_the_consumer_becomes_its_child()
    {
        var stored = NewTraceParent(out _, out _);
        using var producer = MessagingTelemetry.StartSend("rabbitmq", "oms.events", "x.y.v1", Guid.NewGuid(), stored);

        MessagingTelemetry.TraceParentToSend(producer, stored).ShouldBe(producer!.Id);
        MessagingTelemetry.TraceParentToSend(null, stored).ShouldBe(stored);
    }

    [Fact]
    public void A_failed_operation_marks_its_span_as_an_error()
    {
        using var activity = MessagingTelemetry.StartProcess("rabbitmq", "payment", "x.y.v1", Guid.NewGuid(), null);

        MessagingTelemetry.Failed(activity, new InvalidOperationException("boom"));

        activity!.Status.ShouldBe(ActivityStatusCode.Error);
        activity.GetTagItem("error.type").ShouldBe(typeof(InvalidOperationException).FullName);
    }

    [Fact]
    public void Processing_outcomes_are_counted_and_timed_per_message_type()
    {
        using var processed = new MetricCollector<long>(null, MessagingTelemetry.Name, "oms.messaging.processed");
        using var duration = new MetricCollector<double>(null, MessagingTelemetry.Name, "oms.messaging.process.duration");
        var type = $"tests.metrics-{Guid.NewGuid():N}.v1";

        MessagingTelemetry.RecordProcessed("rabbitmq", type, ProcessingOutcome.Retried, TimeSpan.FromMilliseconds(40));
        MessagingTelemetry.RecordProcessed("rabbitmq", type, ProcessingOutcome.Succeeded, TimeSpan.FromMilliseconds(20));

        var mine = processed.GetMeasurementSnapshot().Where(m => Equals(m.Tags["messaging.message.type"], type)).ToList();
        mine.Select(m => m.Tags["oms.outcome"]).ShouldBe(["retried", "succeeded"]);
        mine.ShouldAllBe(m => Equals(m.Tags["messaging.system"], "rabbitmq") && m.Value == 1);
        duration.GetMeasurementSnapshot().Where(m => Equals(m.Tags["messaging.message.type"], type)).Select(m => m.Value).ShouldBe([0.04, 0.02]);
    }

    [Fact]
    public void Sends_are_counted_with_their_outcome()
    {
        using var published = new MetricCollector<long>(null, MessagingTelemetry.Name, "oms.messaging.published");
        var type = $"tests.metrics-{Guid.NewGuid():N}.v1";

        MessagingTelemetry.RecordPublished("kafka", type, succeeded: false);

        var measurement = published.GetMeasurementSnapshot().Single(m => Equals(m.Tags["messaging.message.type"], type));
        measurement.Tags["oms.outcome"].ShouldBe("failed");
        measurement.Tags["messaging.system"].ShouldBe("kafka");
    }
}
