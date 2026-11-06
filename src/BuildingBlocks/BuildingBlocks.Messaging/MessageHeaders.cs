using System.Globalization;
using System.Text;

namespace BuildingBlocks.Messaging;

/// <summary>AMQP headers that complete the envelope (message id, type and correlation id are standard properties).</summary>
public static class MessageHeaders
{
    public const string CausationId = "causation-id";
    public const string TraceParent = "traceparent";
    public const string OccurredAt = "occurred-at";
    public const string RetryCount = "x-retry-count";
    public const string Exception = "x-exception";
    public const string DeadLetterReason = "x-dead-letter-reason";

    /// <summary>Strings arrive from the broker as UTF-8 bytes.</summary>
    public static string? GetString(IDictionary<string, object?>? headers, string name) =>
        headers is not null && headers.TryGetValue(name, out var value)
            ? value switch
            {
                null => null,
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                _ => Convert.ToString(value, CultureInfo.InvariantCulture),
            }
            : null;

    public static int GetInt(IDictionary<string, object?>? headers, string name) =>
        int.TryParse(GetString(headers, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
