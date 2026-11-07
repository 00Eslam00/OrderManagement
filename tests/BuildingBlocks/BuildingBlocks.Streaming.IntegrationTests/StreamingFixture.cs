using BuildingBlocks.Persistence;
using Confluent.Kafka;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Testcontainers.Kafka;
using Testcontainers.MsSql;

[assembly: AssemblyFixture(typeof(BuildingBlocks.Streaming.IntegrationTests.StreamingFixture))]

namespace BuildingBlocks.Streaming.IntegrationTests;

/// <summary>Real Kafka and SQL Server. Hosts are started per consumer group, each with its own database.</summary>
public sealed class StreamingFixture : IAsyncLifetime
{
    public const string PrimaryGroup = "tests-primary";

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private readonly KafkaContainer _kafka = new KafkaBuilder().WithImage("confluentinc/cp-kafka:7.5.0").Build();
    private readonly List<IHost> _hosts = [];

    public IHost Primary { get; private set; } = null!;

    public string BootstrapServers => _kafka.GetBootstrapAddress();

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sqlServer.StartAsync(), _kafka.StartAsync());
        Primary = await StartHost(PrimaryGroup);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in _hosts)
        {
            await host.StopAsync();
            host.Dispose();
        }

        await _sqlServer.DisposeAsync();
        await _kafka.DisposeAsync();
    }

    /// <summary>Starts a service instance whose consumer group (and database) is <paramref name="group"/>.</summary>
    public async Task<IHost> StartHost(string group)
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Streams"] = new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = group }.ConnectionString,
            ["ConnectionStrings:Kafka"] = BootstrapServers,
            ["Kafka:OutboxPollingInterval"] = "00:00:00.050",
            ["Kafka:RetryBackoff"] = "00:00:00.300",
            ["Kafka:RetryAttempts"] = "5",
            ["Kafka:DefaultPartitions"] = "3",
        });
        builder.Services.AddCqrs(typeof(StreamingFixture).Assembly);
        builder.Services.AddServiceDbContext<StreamDbContext>("Streams", "streams");
        builder.Services.AddKafkaStreaming<StreamDbContext>(group, [typeof(CounterIncremented).Assembly], [typeof(CounterProjection).Assembly]);

        var host = builder.Build();
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<StreamDbContext>().Database.EnsureCreatedAsync();
        }

        await host.StartAsync();
        await host.Services.GetRequiredService<KafkaReadiness>().Ready.WaitAsync(TimeSpan.FromSeconds(60));
        _hosts.Add(host);
        return host;
    }

    public static async Task<List<Observation>> Observations(IHost host, Guid orderId)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<StreamDbContext>().Observations
            .Where(o => o.OrderId == orderId)
            .OrderBy(o => o.Id)
            .ToListAsync();
    }

    /// <summary>Committed offsets of a consumer group on a topic, summed over partitions (unset partitions count 0).</summary>
    public async Task<long> CommittedOffsets(string group, string topic)
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = BootstrapServers }).Build();
        var result = await admin.ListConsumerGroupOffsetsAsync([new ConsumerGroupTopicPartitions(group, null)]);
        return result
            .SelectMany(g => g.Partitions)
            .Where(p => p.Topic == topic && p.Offset.Value >= 0)
            .Sum(p => p.Offset.Value);
    }

    /// <summary>Reads a topic from the beginning with a throwaway consumer.</summary>
    public List<ConsumeResult<string, byte[]>> ReadAll(string topic, TimeSpan window)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = BootstrapServers,
            GroupId = $"reader-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
        }).Build();
        consumer.Subscribe(topic);

        var results = new List<ConsumeResult<string, byte[]>>();
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            if (consumer.Consume(TimeSpan.FromMilliseconds(200)) is { Message: not null } result)
            {
                results.Add(result);
            }
        }

        consumer.Close();
        return results;
    }

    public static async Task<T> Eventually<T>(Func<Task<T?>> probe, string because, int timeoutMs = 30_000)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (await probe() is { } found)
            {
                return found;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Timed out waiting until {because}.");
    }
}
