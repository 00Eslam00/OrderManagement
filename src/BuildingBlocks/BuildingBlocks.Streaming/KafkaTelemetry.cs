namespace BuildingBlocks.Streaming;

internal static class KafkaTelemetry
{
    /// <summary>OpenTelemetry <c>messaging.system</c> value.</summary>
    public const string System = "kafka";

    /// <summary>W3C trace context, duplicated from the envelope into a record header.</summary>
    public const string TraceParentHeader = "traceparent";
}
