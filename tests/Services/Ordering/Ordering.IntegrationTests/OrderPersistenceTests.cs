using BuildingBlocks.Application.Abstractions;
using Microsoft.EntityFrameworkCore;
using Ordering.Domain.Orders;

namespace Ordering.IntegrationTests;

public sealed class OrderPersistenceTests(OrderingApiFactory factory)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Order NewOrder() => Order.Place(
        CustomerId.New(),
        Address.Create("1 Main St", "Cairo", "11511", "EG").Value,
        [
            new OrderLineDraft(ProductId.New(), "Keyboard", Money.Create(49.99m, "USD").Value, Quantity.Create(2).Value),
            new OrderLineDraft(ProductId.New(), "Mouse", Money.Create(10m, "USD").Value, Quantity.Create(1).Value),
        ],
        DateTimeOffset.UtcNow).Value;

    [Fact]
    public async Task Order_aggregate_round_trips_with_lines_address_and_money()
    {
        var order = NewOrder();
        order.MarkStockReserved(DateTimeOffset.UtcNow);
        await using (factory.CreateScope(out var db))
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(Ct);
        }

        await using var scope = factory.CreateScope(out var readDb);
        var loaded = await readDb.Orders.SingleAsync(o => o.Id == order.Id, Ct);

        loaded.CustomerId.ShouldBe(order.CustomerId);
        loaded.Status.ShouldBe(OrderStatus.StockReserved);
        loaded.ShippingAddress.ShouldBe(order.ShippingAddress);
        loaded.Total.ShouldBe(Money.Create(109.98m, "USD").Value);
        loaded.Lines.Select(l => (l.ProductId, l.ProductName, l.UnitPrice, l.Quantity))
            .ShouldBe(order.Lines.Select(l => (l.ProductId, l.ProductName, l.UnitPrice, l.Quantity)), ignoreOrder: true);
        loaded.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task Saving_clears_domain_events_after_dispatching_them()
    {
        var order = NewOrder();

        await using var scope = factory.CreateScope(out var db);
        db.Orders.Add(order);
        await db.SaveChangesAsync(Ct);

        order.DomainEvents.ShouldBeEmpty();
        (await db.OrderSummaries.AsNoTracking().SingleAsync(s => s.OrderId == order.Id.Value, Ct)).Status.ShouldBe("Pending");
    }

    [Fact]
    public async Task Concurrent_updates_to_the_same_order_are_detected()
    {
        var order = NewOrder();
        await using (factory.CreateScope(out var db))
        {
            db.Orders.Add(order);
            await db.SaveChangesAsync(Ct);
        }

        await using var scopeA = factory.CreateScope(out var dbA);
        await using var scopeB = factory.CreateScope(out var dbB);
        var copyA = await dbA.Orders.SingleAsync(o => o.Id == order.Id, Ct);
        var copyB = await dbB.Orders.SingleAsync(o => o.Id == order.Id, Ct);

        copyA.MarkStockReserved(DateTimeOffset.UtcNow);
        await dbA.SaveChangesAsync(Ct);

        copyB.Cancel("customer request", DateTimeOffset.UtcNow);
        var conflict = await Should.ThrowAsync<ConcurrencyConflictException>(() => dbB.SaveChangesAsync(Ct));
        conflict.InnerException.ShouldBeOfType<DbUpdateConcurrencyException>();
    }
}
