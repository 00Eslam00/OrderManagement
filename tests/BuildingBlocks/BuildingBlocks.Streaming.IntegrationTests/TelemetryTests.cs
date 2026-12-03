using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using BuildingBlocks.Application.Messaging.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace BuildingBlocks.Streaming.IntegrationTests;

public sealed class TelemetryTests(StreamingFixture fixture) : IDisposable
{
    private static readonly ActivitySource Requests = new("tests.stream-requests");
    private readonly ConcurrentBag<Activity> _spans = [];
    private readonly ActivityListener _listener = new()
    {
        ShouldListenTo = s => s.Name is MessagingTelemetry.Name or "tests.stream-requests",
        Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _listener.Dispose();

    [Fact]
    public async Task A_streamed_event_continues_the_trace_of_the_request_that_wrote_it()
    {
        _listener.ActivityStopped = _spans.Add;
        ActivitySource.AddActivityListener(_listener);
        var key = Guid.NewGuid();
        ActivityTraceId traceId;

        using (var request = Requests.StartActivity("POST /api/v1/orders", ActivityKind.Server))
        {
            traceId = request!.TraceId;
            await using var scope = fixture.Primary.Services.CreateAsyncScope();
            scope.ServiceProvider.GetRequiredService<IMessageOutbox>().Stream(new CounterIncremented(key, 1), key.ToString(), correlationId: key);
            await scope.ServiceProvider.GetRequiredService<StreamDbContext>().SaveChangesAsync(Ct);
        }

        var trace = await StreamingFixture.Eventually(
            () => Task.FromResult(_spans.Where(s => s.TraceId == traceId).ToList() is var spans
                && spans.Any(s => s.DisplayName == "process tests.counter-incremented.v1") ? spans : null),
            "the consumer span joins the request's trace");

        var send = trace.Single(s => s.DisplayName == "send tests.counter-incremented.v1");
        send.Kind.ShouldBe(ActivityKind.Producer);
        send.GetTagItem("messaging.destination.name").ShouldBe("test-counters");
        var process = trace.First(s => s.DisplayName == "process tests.counter-incremented.v1");
        process.Kind.ShouldBe(ActivityKind.Consumer);
        process.ParentSpanId.ShouldBe(send.SpanId);
        process.GetTagItem("messaging.system").ShouldBe("kafka");

        // The record carries the producer span as a header too, for tools that don't read our envelope.
        var record = fixture.ReadAll("test-counters", TimeSpan.FromSeconds(2)).Single(r => r.Message.Key == key.ToString());
        Encoding.UTF8.GetString(record.Message.Headers.GetLastBytes("traceparent")).ShouldBe(send.Id);
    }
}
