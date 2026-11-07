namespace BuildingBlocks.Streaming;

/// <summary>Bound from the "Kafka" section. Bootstrap servers come from the "Kafka" connection string.</summary>
public sealed class KafkaOptions
{
    public const string Section = "Kafka";
    public const string ConnectionStringName = "Kafka";

    /// <summary>False turns off the relay and consumer (e.g. HTTP-only integration tests).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The consumer group id. Set by <c>AddKafkaStreaming</c>: one group per service.</summary>
    public string ServiceName { get; set; } = string.Empty;

    public TimeSpan OutboxPollingInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    public int OutboxBatchSize { get; set; } = 100;

    /// <summary>Retries after the first failed attempt, in-process, before the event is dead-lettered.</summary>
    public int RetryAttempts { get; set; } = 3;

    /// <summary>Backoff grows linearly: RetryBackoff × attempt.</summary>
    public TimeSpan RetryBackoff { get; set; } = TimeSpan.FromSeconds(1);

    public int DefaultPartitions { get; set; } = 6;

    public short ReplicationFactor { get; set; } = 1;

    /// <summary>Per-topic overrides, e.g. shorter retention for high-volume telemetry.</summary>
    public Dictionary<string, KafkaTopicOptions> Topics { get; set; } = [];
}

public sealed class KafkaTopicOptions
{
    public int? Partitions { get; set; }

    public TimeSpan? Retention { get; set; }
}
