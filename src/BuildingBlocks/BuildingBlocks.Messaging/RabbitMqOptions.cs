namespace BuildingBlocks.Messaging;

/// <summary>Bound from the "RabbitMq" section. The broker address is the "RabbitMq" connection string (amqp://...).</summary>
public sealed class RabbitMqOptions
{
    public const string Section = "RabbitMq";
    public const string ConnectionStringName = "RabbitMq";

    /// <summary>False turns off the relay and consumer (e.g. HTTP-only integration tests). Outbox rows still accumulate.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The service's queue name. Set by <c>AddRabbitMqMessaging</c>.</summary>
    public string ServiceName { get; set; } = string.Empty;

    public ushort PrefetchCount { get; set; } = 16;

    /// <summary>
    /// One retry tier per entry. A message that fails on every tier goes to the dead-letter queue.
    /// Empty means the defaults (1s, 5s, 30s); starting empty avoids configuration binding appending to them.
    /// </summary>
    public TimeSpan[] RetryDelays { get; set; } = [];

    public TimeSpan OutboxPollingInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    public int OutboxBatchSize { get; set; } = 100;
}
