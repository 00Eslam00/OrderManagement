using System.Collections.Concurrent;
using System.Globalization;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BuildingBlocks.Streaming;

/// <summary>Bootstrap servers from the "Kafka" connection string.</summary>
public sealed class KafkaConnection(IConfiguration configuration)
{
    public string BootstrapServers =>
        configuration.GetConnectionString(KafkaOptions.ConnectionStringName)
        ?? throw new InvalidOperationException($"Connection string '{KafkaOptions.ConnectionStringName}' is not configured.");
}

/// <summary>
/// Creates topics explicitly (the broker has auto-creation off): partition count decides how far a topic can scale
/// and must not be left to broker defaults. Idempotent; remembers what it already ensured.
/// </summary>
public sealed class KafkaTopicProvisioner(KafkaConnection connection, IOptions<KafkaOptions> options)
{
    private readonly ConcurrentDictionary<string, bool> _ensured = new(StringComparer.Ordinal);

    public async Task EnsureAsync(IEnumerable<string> topics)
    {
        var missing = topics.Distinct().Where(t => !_ensured.ContainsKey(t)).ToList();
        if (missing.Count == 0)
        {
            return;
        }

        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = connection.BootstrapServers }).Build();
        try
        {
            await admin.CreateTopicsAsync(missing.Select(Specification)).ConfigureAwait(false);
        }
        catch (CreateTopicsException ex) when (ex.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
        {
            // Another instance created them first.
        }

        foreach (var topic in missing)
        {
            _ensured[topic] = true;
        }
    }

    private TopicSpecification Specification(string topic)
    {
        var settings = options.Value;
        var baseTopic = topic.EndsWith(".dlt", StringComparison.Ordinal) ? topic[..^4] : topic;
        settings.Topics.TryGetValue(baseTopic, out var overrides);

        var specification = new TopicSpecification
        {
            Name = topic,
            NumPartitions = overrides?.Partitions ?? settings.DefaultPartitions,
            ReplicationFactor = settings.ReplicationFactor,
        };

        if (overrides?.Retention is { } retention && !topic.EndsWith(".dlt", StringComparison.Ordinal))
        {
            specification.Configs = new Dictionary<string, string>
            {
                ["retention.ms"] = ((long)retention.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
            };
        }

        return specification;
    }
}

/// <summary>
/// One idempotent producer per process (acks=all, no duplicates on producer retries), shared by the outbox relay,
/// the direct stream publisher and dead-lettering.
/// </summary>
public sealed class KafkaProducer(KafkaConnection connection) : IDisposable
{
    private readonly Lazy<IProducer<string, byte[]>> _producer = new(() =>
        new ProducerBuilder<string, byte[]>(new ProducerConfig
        {
            BootstrapServers = connection.BootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
            LingerMs = 5,
        }).Build());

    public IProducer<string, byte[]> Producer => _producer.Value;

    public void Dispose()
    {
        if (_producer.IsValueCreated)
        {
            _producer.Value.Flush(TimeSpan.FromSeconds(5));
            _producer.Value.Dispose();
        }
    }
}
