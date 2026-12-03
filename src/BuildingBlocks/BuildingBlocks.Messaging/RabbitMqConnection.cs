using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace BuildingBlocks.Messaging;

/// <summary>
/// One connection per service process, shared by the relay and the consumer (each uses its own channels).
/// Waits for the broker at startup and relies on the client's automatic recovery afterwards.
/// </summary>
public sealed partial class RabbitMqConnection(
    IConfiguration configuration,
    IOptions<RabbitMqOptions> options,
    ILogger<RabbitMqConnection> logger) : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IConnection? _connection;

    /// <summary>Whether a connection exists and is currently open (false while automatic recovery is running).</summary>
    public bool IsOpen => _connection?.IsOpen ?? false;

    public async Task<IConnection> GetAsync(CancellationToken cancellationToken)
    {
        if (_connection is not null)
        {
            return _connection;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_connection is not null)
            {
                return _connection;
            }

            var connectionString = configuration.GetConnectionString(RabbitMqOptions.ConnectionStringName)
                ?? throw new InvalidOperationException($"Connection string '{RabbitMqOptions.ConnectionStringName}' is not configured.");

            var factory = new ConnectionFactory
            {
                Uri = new Uri(connectionString),
                ClientProvidedName = options.Value.ServiceName,
                AutomaticRecoveryEnabled = true,
            };

            while (true)
            {
                try
                {
                    _connection = await factory.CreateConnectionAsync(cancellationToken).ConfigureAwait(false);
                    return _connection;
                }
                catch (BrokerUnreachableException ex)
                {
                    LogBrokerUnreachable(logger, ex);
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync().ConfigureAwait(false);
        }

        _gate.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "RabbitMQ is unreachable; retrying in 2s")]
    private static partial void LogBrokerUnreachable(ILogger logger, Exception exception);
}
