extern alias inventory;
extern alias ordering;
extern alias payment;
extern alias shipping;

using BuildingBlocks.Messaging;
using BuildingBlocks.Streaming;
using Confluent.Kafka;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.Kafka;
using Testcontainers.MsSql;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(EndToEnd.Tests.SystemFixture))]

namespace EndToEnd.Tests;

/// <summary>Hosts one real service in-process with the given settings.</summary>
public sealed class ServiceHost<TProgram>(IReadOnlyDictionary<string, string?> settings) : WebApplicationFactory<TProgram>
    where TProgram : class
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }
    }
}

/// <summary>
/// The whole order workflow: Ordering, Inventory, Payment and Shipping, each with its own database on one
/// SQL Server container, talking through RabbitMQ (workflow) and Kafka (streams), exactly as in production.
/// </summary>
public sealed class SystemFixture : IAsyncLifetime
{
    /// <summary>Orders above this total are declined by the simulated card gateway.</summary>
    public const decimal CardLimit = 1000m;

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder().WithImage("rabbitmq:4.0-management-alpine").Build();
    private readonly KafkaContainer _kafka = new KafkaBuilder().WithImage("confluentinc/cp-kafka:7.5.0").Build();
    private readonly List<IAsyncDisposable> _hosts = [];

    public HttpClient Ordering { get; private set; } = null!;

    public HttpClient Inventory { get; private set; } = null!;

    public HttpClient Payment { get; private set; } = null!;

    public HttpClient Shipping { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sqlServer.StartAsync(), _rabbit.StartAsync(), _kafka.StartAsync());

        Ordering = await Start<ordering::Program>("Ordering", new()
        {
            ["Ordering:FulfillmentTimeouts:Interval"] = "00:00:01",
        });
        Inventory = await Start<inventory::Program>("Inventory", new()
        {
            ["Inventory:ExpiryWorker:Enabled"] = "false",
        });
        Payment = await Start<payment::Program>("Payment", new()
        {
            ["Payment:Gateway:DeclineAmountsAbove"] = CardLimit.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        Shipping = await Start<shipping::Program>("Shipping", new()
        {
            // Fast couriers: pickup after half a second, three moves to the door.
            ["Shipping:Courier:TickInterval"] = "00:00:00.200",
            ["Shipping:Courier:PickupDelay"] = "00:00:00.500",
            ["Shipping:Courier:StepsToDeliver"] = "3",
        });
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in Enumerable.Reverse(_hosts))
        {
            await host.DisposeAsync();
        }

        await _sqlServer.DisposeAsync();
        await _rabbit.DisposeAsync();
        await _kafka.DisposeAsync();
    }

    /// <summary>Every record on <paramref name="topic"/> with key <paramref name="key"/>, read from the beginning.</summary>
    public List<ConsumeResult<string, byte[]>> ReadStream(string topic, string key, TimeSpan window)
    {
        using var consumer = new ConsumerBuilder<string, byte[]>(new ConsumerConfig
        {
            BootstrapServers = _kafka.GetBootstrapAddress(),
            GroupId = $"e2e-reader-{Guid.NewGuid():N}",
            AutoOffsetReset = AutoOffsetReset.Earliest,
            EnableAutoCommit = false,
        }).Build();
        consumer.Subscribe(topic);

        var results = new List<ConsumeResult<string, byte[]>>();
        var deadline = DateTime.UtcNow + window;
        while (DateTime.UtcNow < deadline)
        {
            if (consumer.Consume(TimeSpan.FromMilliseconds(200)) is { Message: not null } result && result.Message.Key == key)
            {
                results.Add(result);
            }
        }

        consumer.Close();
        return results;
    }

    private async Task<HttpClient> Start<TProgram>(string service, Dictionary<string, string?> settings)
        where TProgram : class
    {
        settings[$"ConnectionStrings:{service}"] = new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = service }.ConnectionString;
        settings["ConnectionStrings:RabbitMq"] = _rabbit.GetConnectionString();
        settings["Database:ApplyMigrationsOnStartup"] = "true";
        settings["RabbitMq:OutboxPollingInterval"] = "00:00:00.100";
        settings["RabbitMq:RetryDelays:0"] = "00:00:00.250";
        settings["RabbitMq:RetryDelays:1"] = "00:00:00.500";
        settings["ConnectionStrings:Kafka"] = _kafka.GetBootstrapAddress();
        settings["Kafka:OutboxPollingInterval"] = "00:00:00.100";
        settings["Kafka:RetryBackoff"] = "00:00:00.300";
        settings["Kafka:DefaultPartitions"] = "3";

        var host = new ServiceHost<TProgram>(settings);
        _hosts.Add(host);
        var client = host.CreateClient();

        // Don't start testing until the service's queue exists and is being consumed.
        await host.Services.GetRequiredService<RabbitMqReadiness>().Ready.WaitAsync(TimeSpan.FromSeconds(60));
        if (host.Services.GetService<KafkaReadiness>() is { } kafka)
        {
            await kafka.Ready.WaitAsync(TimeSpan.FromSeconds(60));
        }
        return client;
    }
}
