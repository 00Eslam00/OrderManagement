using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;

namespace BuildingBlocks.Streaming;

/// <summary>
/// The JSON wrapper around every Kafka record value (ADR-0006, ADR-0012). Self-describing, so a stream can be
/// replayed or read by tools without knowing the producer. <see cref="Type"/> carries the version suffix
/// (<c>….v1</c>). Readers ignore unknown fields, so metadata can be added without breaking anyone.
/// </summary>
public sealed record StreamEnvelope(
    Guid MessageId,
    string Type,
    DateTimeOffset OccurredAt,
    Guid? CorrelationId,
    Guid? CausationId,
    string? TraceParent,
    JsonElement Payload)
{
    public static StreamEnvelope Create(
        Guid messageId,
        string type,
        DateTimeOffset occurredAt,
        Guid? correlationId,
        Guid? causationId,
        string? traceParent,
        string payloadJson)
    {
        using var payload = JsonDocument.Parse(payloadJson);
        return new StreamEnvelope(messageId, type, occurredAt, correlationId, causationId, traceParent, payload.RootElement.Clone());
    }

    public static StreamEnvelope Parse(byte[] bytes) =>
        JsonSerializer.Deserialize<StreamEnvelope>(bytes, MessageSerializer.Options)
        ?? throw new JsonException("Empty stream envelope.");

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, MessageSerializer.Options);
}
