using Oms.Ops;

namespace Oms.Ops.Tests;

public sealed class OpsCommandTests
{
    [Fact]
    public void Lists_a_services_dead_letter_queue()
    {
        var command = OpsCommand.Parse(["dlq", "list", "payment"]);

        command.ShouldBe(new OpsCommand(OpsAction.ListQueue, "payment", OpsCommand.DefaultMax));
    }

    [Fact]
    public void Replays_a_services_dead_letter_queue_up_to_a_limit()
    {
        var command = OpsCommand.Parse(["dlq", "replay", "inventory", "--max", "25"]);

        command.ShouldBe(new OpsCommand(OpsAction.ReplayQueue, "inventory", 25));
    }

    [Fact]
    public void Replays_a_dead_letter_topic()
    {
        var command = OpsCommand.Parse(["dlt", "replay", "order-events"]);

        command.ShouldBe(new OpsCommand(OpsAction.ReplayTopic, "order-events", OpsCommand.DefaultMax));
    }

    [Theory]
    [InlineData]
    [InlineData("dlq")]
    [InlineData("dlq", "purge", "payment")]
    [InlineData("dlt", "list", "order-events")]
    [InlineData("dlq", "replay", "payment", "--max", "zero")]
    [InlineData("dlq", "replay", "payment", "--max", "0")]
    [InlineData("dlq", "replay", "payment", "--force")]
    public void Anything_else_is_a_usage_error(params string[] args)
    {
        Should.Throw<UsageException>(() => OpsCommand.Parse(args)).Message.ShouldContain("Usage");
    }
}
