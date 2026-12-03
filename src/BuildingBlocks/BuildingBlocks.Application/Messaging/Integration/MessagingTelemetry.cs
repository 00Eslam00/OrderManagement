using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace BuildingBlocks.Application.Messaging.Integration;

/// <summary>What happened to a consumed message.</summary>
public enum ProcessingOutcome
{
    /// <summary>Handled and committed.</summary>
    Succeeded,

    /// <summary>Already handled before (inbox hit); skipped.</summary>
    Duplicate,

    /// <summary>Failed; scheduled for another attempt.</summary>
    Retried,

    /// <summary>Failed for good (or unreadable); moved to the dead-letter queue/topic.</summary>
    DeadLettered,
}

/// <summary>
/// Traces and metrics for both transports (RabbitMQ and Kafka), so a request can be followed across services in one
/// trace: the outbox row stores the W3C <c>traceparent</c> of the code that wrote it, the relay sends it as a
/// producer span under that context, and the consumer starts a consumer span as that producer span's child. Anything
/// the handler writes to the outbox then records the consumer span, and the chain continues.
/// Plain <see cref="System.Diagnostics"/> types, so the Application layer stays free of OpenTelemetry packages; the
/// web host subscribes to <see cref="Name"/>.
/// </summary>
public static class MessagingTelemetry
{
    public const string Name = "OMS.Messaging";

    private static readonly ActivitySource Source = new(Name);
    private static readonly Meter Meter = new(Name);

    private static readonly Counter<long> Published = Meter.CreateCounter<long>(
        "oms.messaging.published", "{message}", "Messages handed to a broker by the outbox relays.");

    private static readonly Counter<long> Processed = Meter.CreateCounter<long>(
        "oms.messaging.processed", "{message}", "Messages consumed, by outcome.");

    private static readonly Histogram<double> ProcessDuration = Meter.CreateHistogram<double>(
        "oms.messaging.process.duration", "s", "Time to handle one message attempt, including its transaction.");

    /// <summary>A producer span for relaying an outbox row, parented to the context that wrote the row.</summary>
    public static Activity? StartSend(string system, string destination, string messageType, Guid messageId, string? traceParent) =>
        Start(ActivityKind.Producer, "send", system, destination, messageType, messageId, traceParent);

    /// <summary>A consumer span for handling a message, continuing the trace in its <c>traceparent</c>.</summary>
    public static Activity? StartProcess(string system, string destination, string messageType, Guid messageId, string? traceParent) =>
        Start(ActivityKind.Consumer, "process", system, destination, messageType, messageId, traceParent);

    /// <summary>The traceparent to put on the wire: the producer span if one is being recorded, else what was stored.</summary>
    public static string? TraceParentToSend(Activity? producer, string? stored) => producer?.Id ?? stored;

    public static void Failed(Activity? activity, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        if (activity is null)
        {
            return;
        }

        activity.SetStatus(ActivityStatusCode.Error, exception.Message);
        activity.SetTag("error.type", exception.GetType().FullName);
    }

    public static void RecordPublished(string system, string messageType, bool succeeded) =>
        Published.Add(1, Tags(system, messageType, succeeded ? "succeeded" : "failed"));

    public static void RecordProcessed(string system, string messageType, ProcessingOutcome outcome, TimeSpan elapsed)
    {
        var tags = Tags(system, messageType, OutcomeName(outcome));
        Processed.Add(1, tags);
        ProcessDuration.Record(elapsed.TotalSeconds, tags);
    }

    private static Activity? Start(
        ActivityKind kind, string operation, string system, string destination, string messageType, Guid messageId, string? traceParent)
    {
        ActivityContext.TryParse(traceParent, traceState: null, isRemote: true, out var parent);
        var activity = Source.StartActivity($"{operation} {messageType}", kind, parent);
        activity?
            .SetTag("messaging.system", system)
            .SetTag("messaging.operation.type", operation)
            .SetTag("messaging.destination.name", destination)
            .SetTag("messaging.message.id", messageId.ToString())
            .SetTag("messaging.message.type", messageType);
        return activity;
    }

    private static TagList Tags(string system, string messageType, string outcome) => new()
    {
        { "messaging.system", system },
        { "messaging.message.type", messageType },
        { "oms.outcome", outcome },
    };

    private static string OutcomeName(ProcessingOutcome outcome) => outcome switch
    {
        ProcessingOutcome.Succeeded => "succeeded",
        ProcessingOutcome.Duplicate => "duplicate",
        ProcessingOutcome.Retried => "retried",
        ProcessingOutcome.DeadLettered => "dead_lettered",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, null),
    };
}
