using System.Text;
using System.Text.Json;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Streaming;
using Confluent.Kafka;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using TestSupport;
using Testcontainers.Kafka;
using Testcontainers.MsSql;
using Testcontainers.Redis;

[assembly: AssemblyFixture(typeof(Tracking.IntegrationTests.TrackingFixture))]

namespace Tracking.IntegrationTests;

/// <summary>One Tracking instance. Several share Redis (the SignalR backplane) and the Kafka consumer group.</summary>
public sealed class TrackingHost(IReadOnlyDictionary<string, string?> settings) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        foreach (var (key, value) in settings)
        {
            builder.UseSetting(key, value);
        }
    }

    /// <summary>A SignalR client connected to this instance as the holder of <paramref name="token"/>.</summary>
    public async Task<HubConnection> Connect(string? token)
    {
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(Server.BaseAddress, "/hubs/tracking"), options =>
            {
                options.HttpMessageHandlerFactory = _ => Server.CreateHandler();
                options.Transports = HttpTransportType.LongPolling; // TestServer has no real sockets
                if (token is not null)
                {
                    options.AccessTokenProvider = () => Task.FromResult<string?>(token);
                }
            })
            .Build();

        await connection.StartAsync(TestContext.Current.CancellationToken);
        return connection;
    }
}

/// <summary>
/// Real SQL Server, Kafka and Redis, with two Tracking instances (A and B). Tests publish stream envelopes straight
/// to Kafka, exactly as Ordering and Shipping do, and watch what SignalR clients receive.
/// </summary>
public sealed class TrackingFixture : IAsyncLifetime
{
    /// <summary>Long enough that only the first position and the arrival of a fast burst get through.</summary>
    public static readonly TimeSpan LocationPushInterval = TimeSpan.FromSeconds(10);

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private readonly KafkaContainer _kafka = new KafkaBuilder().WithImage("confluentinc/cp-kafka:7.5.0").Build();
    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7.4-alpine").Build();
    private readonly MessageTypeRegistry _registry = new([typeof(Contracts.Ordering.OrderPlaced).Assembly]);
    private IProducer<string, byte[]> _producer = null!;

    public TrackingHost A { get; private set; } = null!;

    public TrackingHost B { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sqlServer.StartAsync(), _kafka.StartAsync(), _redis.StartAsync());

        var settings = new Dictionary<string, string?>(TestTokens.Instance.ServiceSettings)
        {
            ["ConnectionStrings:Tracking"] = new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = "Tracking" }.ConnectionString,
            ["ConnectionStrings:Kafka"] = _kafka.GetBootstrapAddress(),
            ["ConnectionStrings:Redis"] = _redis.GetConnectionString(),
            ["Database:ApplyMigrationsOnStartup"] = "true",
            ["Kafka:DefaultPartitions"] = "3",
            ["Kafka:RetryBackoff"] = "00:00:00.200",
            ["Tracking:MinLocationPushInterval"] = LocationPushInterval.ToString(),
        };

        A = await Start(settings);
        B = await Start(settings);
        _producer = new ProducerBuilder<string, byte[]>(new ProducerConfig { BootstrapServers = _kafka.GetBootstrapAddress() }).Build();
    }

    public async ValueTask DisposeAsync()
    {
        _producer.Dispose();
        await A.DisposeAsync();
        await B.DisposeAsync();
        await Task.WhenAll(_sqlServer.DisposeAsync().AsTask(), _kafka.DisposeAsync().AsTask(), _redis.DisposeAsync().AsTask());
    }

    /// <summary>Appends a stream event the way the producing services do (envelope, keyed by order id).</summary>
    public async Task Publish(object message, Guid orderId)
    {
        var descriptor = _registry.Describe(message.GetType());
        var envelope = StreamEnvelope.Create(
            Guid.NewGuid(), descriptor.Name, DateTimeOffset.UtcNow, orderId, null, null,
            JsonSerializer.Serialize(message, message.GetType(), MessageSerializer.Options));

        await _producer.ProduceAsync(descriptor.Topic!, new Message<string, byte[]>
        {
            Key = orderId.ToString(),
            Value = envelope.ToBytes(),
            Headers = new Headers { { "type", Encoding.UTF8.GetBytes(descriptor.Name) } },
        });
    }

    private static async Task<TrackingHost> Start(Dictionary<string, string?> settings)
    {
        var host = new TrackingHost(settings);
        _ = host.Server;
        await host.Services.GetRequiredService<KafkaReadiness>().Ready.WaitAsync(TimeSpan.FromSeconds(60));
        return host;
    }
}
