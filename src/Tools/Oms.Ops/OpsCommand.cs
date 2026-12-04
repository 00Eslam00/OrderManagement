using System.Globalization;

namespace Oms.Ops;

public enum OpsAction
{
    ListQueue,
    ReplayQueue,
    ReplayTopic,
}

public sealed class UsageException(string problem) : Exception($"{problem}{Environment.NewLine}{Environment.NewLine}{OpsCommand.Usage}");

/// <summary>What the operator asked for. <see cref="Target"/> is a service name (queues) or a topic.</summary>
public sealed record OpsCommand(OpsAction Action, string Target, int Max)
{
    public const int DefaultMax = 1000;

    public const string Usage = """
        Usage:
          oms-ops dlq list   <service> [--max N]   show dead-lettered messages and why they failed
          oms-ops dlq replay <service> [--max N]   send them back to the service queue with fresh retries
          oms-ops dlt replay <topic>               republish a Kafka dead-letter topic onto <topic>

        Connections come from ConnectionStrings__RabbitMq and ConnectionStrings__Kafka.
        """;

    public static OpsCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count < 3)
        {
            throw new UsageException("Missing arguments.");
        }

        var action = (args[0], args[1]) switch
        {
            ("dlq", "list") => OpsAction.ListQueue,
            ("dlq", "replay") => OpsAction.ReplayQueue,
            ("dlt", "replay") => OpsAction.ReplayTopic,
            _ => throw new UsageException($"Unknown command '{args[0]} {args[1]}'."),
        };

        var max = DefaultMax;
        for (var i = 3; i < args.Count; i += 2)
        {
            if (args[i] != "--max" || i + 1 >= args.Count
                || !int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out max) || max < 1)
            {
                throw new UsageException($"Unexpected option '{args[i]}'.");
            }
        }

        return new OpsCommand(action, args[2], max);
    }
}
