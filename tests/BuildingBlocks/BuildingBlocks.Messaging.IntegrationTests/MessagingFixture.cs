using System.Collections.Concurrent;
using System.Text;
using BuildingBlocks.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Testcontainers.MsSql;
using Testcontainers.RabbitMq;

[assembly: AssemblyFixture(typeof(BuildingBlocks.Messaging.IntegrationTests.MessagingFixture))]

namespace BuildingBlocks.Messaging.IntegrationTests;

/// <summary>A received AMQP message, as seen by a test observer.</summary>
public sealed record Observed(string? Type, string? MessageId, string? CorrelationId, IDictionary<string, object?> Headers, string Body)
{
    public string Header(string name) => Headers.TryGetValue(name, out var v) ? v switch
    {
        byte[] bytes => Encoding.UTF8.GetString(bytes),
        _ => v?.ToString() ?? string.Empty,
    } : string.Empty;
}

/// <summary>
/// Runs the test service (outbox relay + consumer) in a generic host against real SQL Server and RabbitMQ,
/// plus a raw observer connection that records what reaches the broker.
/// </summary>
public sealed class MessagingFixture : IAsyncLifetime
{
    public const string ServiceName = "tests-svc";

    private readonly MsSqlContainer _sqlServer = new MsSqlBuilder().WithImage("mcr.microsoft.com/mssql/server:2022-latest").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder().WithImage("rabbitmq:4.0-management-alpine").Build();
    private IHost _host = null!;
    private IConnection _observerConnection = null!;
    private IChannel _observer = null!;

    public IServiceProvider Services => _host.Services;

    public ConcurrentQueue<Observed> PublishedEvents { get; } = new();

    public ConcurrentQueue<Observed> DeadLetters { get; } = new();

    public async ValueTask InitializeAsync()
    {
        await Task.WhenAll(_sqlServer.StartAsync(), _rabbit.StartAsync());

        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Tests"] = new SqlConnectionStringBuilder(_sqlServer.GetConnectionString()) { InitialCatalog = "MessagingTests" }.ConnectionString,
            ["ConnectionStrings:RabbitMq"] = _rabbit.GetConnectionString(),
            ["RabbitMq:RetryDelays:0"] = "00:00:00.200",
            ["RabbitMq:RetryDelays:1"] = "00:00:00.400",
            ["RabbitMq:OutboxPollingInterval"] = "00:00:00.050",
        });
        builder.Services.AddCqrs(typeof(MessagingFixture).Assembly);
        builder.Services.AddServiceDbContext<TestDbContext>("Tests", "tests");
        builder.Services.AddRabbitMqMessaging<TestDbContext>(ServiceName, [typeof(Ping).Assembly], [typeof(PingHandler).Assembly]);
        _host = builder.Build();

        await using (var scope = _host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TestDbContext>().Database.EnsureCreatedAsync();
        }

        await _host.StartAsync();
        await _host.Services.GetRequiredService<RabbitMqReadiness>().Ready.WaitAsync(TimeSpan.FromSeconds(30));
        await ObserveAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _observer.DisposeAsync();
        await _observerConnection.DisposeAsync();
        await _host.StopAsync();
        _host.Dispose();
        await _sqlServer.DisposeAsync();
        await _rabbit.DisposeAsync();
    }

    /// <summary>Publishes raw bytes straight to the service queue, bypassing the outbox (simulates redelivery or bad producers).</summary>
    public async Task PublishRawToServiceQueue(string type, Guid messageId, string json)
    {
        var props = new BasicProperties { Type = type, MessageId = messageId.ToString(), ContentType = "application/json" };
        await _observer.BasicPublishAsync(string.Empty, ServiceName, mandatory: true, props, Encoding.UTF8.GetBytes(json));
    }

    public async Task<int> CountWidgets(Guid orderId)
    {
        await using var scope = _host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TestDbContext>().Widgets.CountAsync(w => w.OrderId == orderId);
    }

    public static async Task<T> Eventually<T>(Func<T?> probe, string because, int timeoutMs = 15_000)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (probe() is { } found)
            {
                return found;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"Timed out waiting until {because}.");
    }

    private async Task ObserveAsync()
    {
        _observerConnection = await new ConnectionFactory { Uri = new Uri(_rabbit.GetConnectionString()) }.CreateConnectionAsync();
        _observer = await _observerConnection.CreateChannelAsync();

        // Every event published to the events exchange.
        var events = (await _observer.QueueDeclareAsync(exclusive: true)).QueueName;
        await _observer.QueueBindAsync(events, RabbitMqTopology.EventsExchange, "#");
        await Consume(events, PublishedEvents);

        // The service's dead-letter queue (already declared by the consumer at startup).
        await Consume($"{ServiceName}.dlq", DeadLetters);
    }

    private async Task Consume(string queue, ConcurrentQueue<Observed> sink)
    {
        var consumer = new AsyncEventingBasicConsumer(_observer);
        consumer.ReceivedAsync += (_, ea) =>
        {
            var p = ea.BasicProperties;
            sink.Enqueue(new Observed(p.Type, p.MessageId, p.CorrelationId, p.Headers ?? new Dictionary<string, object?>(), Encoding.UTF8.GetString(ea.Body.Span)));
            return Task.CompletedTask;
        };
        await _observer.BasicConsumeAsync(queue, autoAck: true, consumer);
    }
}
