using System.Collections.Concurrent;
using System.Diagnostics;
using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace BuildingBlocks.Messaging.IntegrationTests;

public sealed class TelemetryTests(MessagingFixture fixture) : IDisposable
{
    private static readonly ActivitySource Requests = new("tests.requests");
    private readonly ConcurrentBag<Activity> _spans = [];
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = s => s.Name is MessagingTelemetry.Name or "tests.requests",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _listener.Dispose();

    private void Listen()
    {
        _listener.ActivityStopped = _spans.Add;
        ActivitySource.AddActivityListener(_listener);
    }

    [Fact]
    public async Task A_message_continues_the_trace_of_the_request_that_sent_it()
    {
        Listen();
        var orderId = Guid.NewGuid();
        ActivityTraceId traceId;

        using (var request = Requests.StartActivity("POST /api/v1/orders", ActivityKind.Server))
        {
            traceId = request!.TraceId;
            await using var scope = fixture.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Send(new Ping(orderId, "traced"), correlationId: orderId);
            await scope.ServiceProvider.GetRequiredService<TestDbContext>().SaveChangesAsync(Ct);
        }

        // The handler's reply carries the same trace on the wire...
        var pong = await MessagingFixture.Eventually(
            () => fixture.PublishedEvents.FirstOrDefault(e => e.Type == "tests.pong.v1" && e.Body.Contains(orderId.ToString(), StringComparison.Ordinal)),
            "the pong is published");
        ActivityContext.Parse(pong.Header(MessageHeaders.TraceParent), null).TraceId.ShouldBe(traceId);

        // ...and the spans chain: request -> send ping -> process ping -> send pong.
        var trace = await MessagingFixture.Eventually(
            () => _spans.Where(s => s.TraceId == traceId).ToList() is { Count: >= 4 } spans ? spans : null,
            "the request, send, process and reply spans are recorded");
        var send = trace.Single(s => s.DisplayName == "send tests.ping.v1");
        var process = trace.Single(s => s.DisplayName == "process tests.ping.v1");
        var reply = trace.Single(s => s.DisplayName == "send tests.pong.v1");

        send.Kind.ShouldBe(ActivityKind.Producer);
        send.ParentSpanId.ShouldBe(trace.Single(s => s.DisplayName == "POST /api/v1/orders").SpanId);
        process.Kind.ShouldBe(ActivityKind.Consumer);
        process.ParentSpanId.ShouldBe(send.SpanId);
        process.GetTagItem("messaging.destination.name").ShouldBe(MessagingFixture.ServiceName);
        reply.ParentSpanId.ShouldBe(process.SpanId);
    }

    [Fact]
    public async Task Processing_outcomes_are_counted()
    {
        using var processed = new MetricCollector<long>(null, MessagingTelemetry.Name, "oms.messaging.processed");
        var messageId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var flakyId = Guid.NewGuid();

        // The same message twice (a redelivery), one that fails once, and one nobody understands.
        var ping = $$"""{"orderId":"{{orderId}}","text":"twice"}""";
        await fixture.PublishRawToServiceQueue("tests.ping.v1", messageId, ping);
        await fixture.PublishRawToServiceQueue("tests.ping.v1", messageId, ping);
        await fixture.PublishRawToServiceQueue("tests.flaky.v1", Guid.NewGuid(), $$"""{"orderId":"{{flakyId}}","failTimes":1}""");
        var unknownType = $"tests.unknown-{Guid.NewGuid():N}.v1";
        await fixture.PublishRawToServiceQueue(unknownType, Guid.NewGuid(), "{}");

        string[] Outcomes(string type) =>
        [
            .. processed.GetMeasurementSnapshot()
                .Where(m => Equals(m.Tags["messaging.message.type"], type) && Equals(m.Tags["messaging.system"], "rabbitmq"))
                .Select(m => (string)m.Tags["oms.outcome"]!)
                .Order(),
        ];

        await MessagingFixture.Eventually(() => Outcomes(unknownType) is ["dead_lettered"] ? "counted" : null, "the unknown message is counted");
        await MessagingFixture.Eventually(
            () => Outcomes("tests.flaky.v1").Contains("retried") && Outcomes("tests.flaky.v1").Contains("succeeded") ? "counted" : null,
            "the flaky message's retry and success are counted");
        await MessagingFixture.Eventually(
            () => Outcomes("tests.ping.v1").Contains("duplicate") && Outcomes("tests.ping.v1").Contains("succeeded") ? "counted" : null,
            "the redelivered ping is counted as a duplicate");
    }
}
