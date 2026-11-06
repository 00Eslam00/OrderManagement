using BuildingBlocks.Domain;
using Ordering.Domain.Orders;
using Ordering.Domain.Orders.Events;
using static Ordering.Domain.Tests.OrderMother;

namespace Ordering.Domain.Tests;

public sealed class OrderStatusTransitionTests
{
    private static readonly DateTimeOffset ChangedAt = PlacedAt.AddHours(1);

    /// <summary>The complete state machine. Every pair not listed here must be rejected.</summary>
    private static readonly HashSet<(OrderStatus From, OrderStatus To)> Allowed =
    [
        (OrderStatus.Pending, OrderStatus.StockReserved),
        (OrderStatus.Pending, OrderStatus.Cancelled),
        (OrderStatus.Pending, OrderStatus.Failed),
        (OrderStatus.StockReserved, OrderStatus.Paid),
        (OrderStatus.StockReserved, OrderStatus.Cancelled),
        (OrderStatus.StockReserved, OrderStatus.Failed),
        (OrderStatus.Paid, OrderStatus.Shipped),
        (OrderStatus.Paid, OrderStatus.Cancelled),
        (OrderStatus.Shipped, OrderStatus.Delivered),
    ];

    public static TheoryData<OrderStatus, OrderStatus, bool> AllTransitions()
    {
        var data = new TheoryData<OrderStatus, OrderStatus, bool>();
        foreach (var from in Enum.GetValues<OrderStatus>())
        {
            // Nothing transitions *into* Pending; orders are born there.
            foreach (var to in Enum.GetValues<OrderStatus>().Where(s => s != OrderStatus.Pending))
            {
                data.Add(from, to, Allowed.Contains((from, to)));
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(AllTransitions))]
    public void Enforces_the_order_state_machine(OrderStatus from, OrderStatus to, bool allowed)
    {
        var order = InStatus(from);

        var result = Apply(order, to);

        if (allowed)
        {
            result.IsSuccess.ShouldBeTrue();
            order.Status.ShouldBe(to);
            order.UpdatedAt.ShouldBe(ChangedAt);
            var changed = order.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<OrderStatusChanged>();
            changed.From.ShouldBe(from);
            changed.To.ShouldBe(to);
            changed.ChangedAt.ShouldBe(ChangedAt);
        }
        else
        {
            result.Error.ShouldBe(OrderErrors.InvalidTransition(from, to));
            result.Error.Type.ShouldBe(ErrorType.Conflict);
            order.Status.ShouldBe(from);
            order.DomainEvents.ShouldBeEmpty();
        }
    }

    [Fact]
    public void Cancelling_records_the_reason()
    {
        var order = InStatus(OrderStatus.Pending);

        order.Cancel("  found it cheaper  ", ChangedAt);

        order.StatusReason.ShouldBe("found it cheaper");
        order.DomainEvents.OfType<OrderStatusChanged>().Single().Reason.ShouldBe("found it cheaper");
    }

    [Fact]
    public void Failing_records_the_reason()
    {
        var order = InStatus(OrderStatus.StockReserved);

        order.Fail("payment declined", ChangedAt);

        order.StatusReason.ShouldBe("payment declined");
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void Cancelling_or_failing_requires_a_reason(string reason)
    {
        var order = InStatus(OrderStatus.Pending);

        order.Cancel(reason, ChangedAt).Error.ShouldBe(OrderErrors.ReasonRequired);
        order.Fail(reason, ChangedAt).Error.ShouldBe(OrderErrors.ReasonRequired);
        order.Status.ShouldBe(OrderStatus.Pending);
    }

    private static Result Apply(Order order, OrderStatus to) => to switch
    {
        OrderStatus.StockReserved => order.MarkStockReserved(ChangedAt),
        OrderStatus.Paid => order.MarkPaid(ChangedAt),
        OrderStatus.Shipped => order.MarkShipped(ChangedAt),
        OrderStatus.Delivered => order.MarkDelivered(ChangedAt),
        OrderStatus.Cancelled => order.Cancel("reason", ChangedAt),
        OrderStatus.Failed => order.Fail("reason", ChangedAt),
        _ => throw new ArgumentOutOfRangeException(nameof(to)),
    };
}
