using BuildingBlocks.Messaging;
using BuildingBlocks.Streaming;
using Oms.Ops;
using RabbitMQ.Client;

// Operator tasks the services don't do for themselves (ADR-0018). Exit codes: 0 done, 1 failed, 2 usage.
OpsCommand command;
try
{
    command = OpsCommand.Parse(args);
}
catch (UsageException ex)
{
    await Console.Error.WriteLineAsync(ex.Message);
    return 2;
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancel.Cancel();
};

try
{
    switch (command.Action)
    {
        case OpsAction.ListQueue:
        {
            await using var connection = await ConnectRabbitMq(cancel.Token);
            var listed = await DeadLetterQueueReplay.PeekAsync(connection, command.Target, command.Max, cancel.Token);
            foreach (var m in listed)
            {
                Console.WriteLine($"{m.MessageId}  {m.Type}  correlation={m.CorrelationId}  retries={m.RetryCount}");
                Console.WriteLine($"    reason:    {m.Reason}");
                Console.WriteLine($"    exception: {m.Exception}");
                Console.WriteLine($"    body:      {(m.Body.Length > 300 ? m.Body[..300] + "..." : m.Body)}");
            }

            Console.WriteLine($"{listed.Count} message(s) in {RabbitMqTopology.DeadLetterQueue(command.Target)}");
            break;
        }

        case OpsAction.ReplayQueue:
        {
            await using var connection = await ConnectRabbitMq(cancel.Token);
            var replayed = await DeadLetterQueueReplay.ReplayAsync(connection, command.Target, command.Max, cancel.Token);
            Console.WriteLine($"Replayed {replayed} message(s) from {RabbitMqTopology.DeadLetterQueue(command.Target)} to {command.Target}");
            break;
        }

        case OpsAction.ReplayTopic:
        {
            var replayed = await DeadLetterTopicReplay.ReplayAsync(Required("ConnectionStrings__Kafka"), command.Target, cancel.Token);
            Console.WriteLine($"Replayed {replayed} record(s) from {command.Target}.dlt to {command.Target}");
            break;
        }
    }

    return 0;
}
catch (Exception ex) when (ex is not OutOfMemoryException)
{
    await Console.Error.WriteLineAsync($"Failed: {ex.GetType().Name}: {ex.Message}");
    return 1;
}

static async Task<IConnection> ConnectRabbitMq(CancellationToken cancellationToken) =>
    await new ConnectionFactory { Uri = new Uri(Required("ConnectionStrings__RabbitMq")), ClientProvidedName = "oms-ops" }
        .CreateConnectionAsync(cancellationToken);

static string Required(string name) =>
    Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Set {name}.");
