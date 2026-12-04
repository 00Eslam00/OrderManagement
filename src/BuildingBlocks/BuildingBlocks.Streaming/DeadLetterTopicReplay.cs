using System.Text;
using Confluent.Kafka;

namespace BuildingBlocks.Streaming;

/// <summary>
/// Replays <c>{topic}.dlt</c> onto <c>{topic}</c> (ADR-0012, ADR-0018). The record keeps its key (so its partition
/// and order relative to newer events of the same aggregate) and envelope (so its message id); the dead-letter
/// headers stay behind. Every consumer group reads it again: the one that failed handles it, the others drop it in
/// their inbox. Progress is committed per record by the group <c>oms-replay.{topic}</c>, so a second replay only
/// takes what was dead-lettered since.
/// </summary>
public static class DeadLetterTopicReplay
{
    public const string ReplayedFrom = "x-replayed-from";

    private static readonly string[] DeadLetterHeaders = ["x-dead-letter-reason", "x-consumer-group", "x-original-offset", "x-dead-lettered-at", "x-exception"];

    public static async Task<int> ReplayAsync(string bootstrapServers, string topic, CancellationToken cancellationToken)
    {
        var deadLetterTopic = $"{topic}.dlt";

        int partitions;
        using (var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = bootstrapServers }).Build())
        {
            var metadata = admin.GetMetadata(deadLetterTopic, TimeSpan.FromSeconds(10)).Topics.SingleOrDefault();
            if (metadata is null || metadata.Error.IsError || metadata.Partitions.Count == 0)
            {
                return 0; // nothing was ever dead-lettered
            }

            partitions = metadata.Partitions.Count;
        }

        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = bootstrapServers,
            GroupId = $"oms-replay.{topic}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
            EnablePartitionEof = true,
        }).Build();
        using var producer = new ProducerBuilder<string, byte[]>(new ProducerConfig
        {
            BootstrapServers = bootstrapServers,
            Acks = Acks.All,
            EnableIdempotence = true,
        }).Build();

        consumer.Assign(Enumerable.Range(0, partitions).Select(p => new TopicPartitionOffset(deadLetterTopic, p, Offset.Stored)));

        var replayed = 0;
        var atEnd = new HashSet<int>();
        while (atEnd.Count < partitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var record = consumer.Consume(TimeSpan.FromSeconds(10));
            if (record is null)
            {
                break; // no progress for a while: treat as the end
            }

            if (record.IsPartitionEOF)
            {
                atEnd.Add(record.Partition.Value);
                continue;
            }

            atEnd.Remove(record.Partition.Value);
            var headers = new Headers();
            foreach (var header in record.Message.Headers ?? [])
            {
                if (!DeadLetterHeaders.Contains(header.Key, StringComparer.Ordinal))
                {
                    headers.Add(header.Key, header.GetValueBytes());
                }
            }

            var original = record.Message.Headers?.TryGetLastBytes("x-original-offset", out var bytes) == true
                ? Encoding.UTF8.GetString(bytes)
                : record.TopicPartitionOffset.ToString();
            headers.Add(ReplayedFrom, Encoding.UTF8.GetBytes(original));

            await producer.ProduceAsync(
                topic,
                new Message<string, byte[]> { Key = record.Message.Key, Value = record.Message.Value, Headers = headers },
                cancellationToken).ConfigureAwait(false);
            consumer.Commit([new TopicPartitionOffset(record.TopicPartition, record.Offset + 1)]);
            replayed++;
        }

        consumer.Close();
        return replayed;
    }
}
