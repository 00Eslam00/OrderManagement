using BuildingBlocks.Domain;
using Inventory.Domain.Stock;
using Inventory.Domain.Stock.Events;

namespace Inventory.Domain.Tests;

public sealed class StockItemTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(15);

    private static StockItem Item(int onHand = 10)
    {
        var item = StockItem.Create(ProductId.New(), onHand, Now).Value;
        item.ClearDomainEvents();
        return item;
    }

    [Fact]
    public void New_stock_item_has_everything_available()
    {
        var productId = ProductId.New();

        var item = StockItem.Create(productId, 10, Now).Value;

        item.Id.ShouldBe(productId);
        item.QuantityOnHand.ShouldBe(10);
        item.QuantityReserved.ShouldBe(0);
        item.QuantityAvailable.ShouldBe(10);
        item.UpdatedAt.ShouldBe(Now);
    }

    [Fact]
    public void Stock_cannot_start_negative()
    {
        StockItem.Create(ProductId.New(), -1, Now).Error.ShouldBe(StockErrors.NegativeQuantity);
    }

    [Fact]
    public void Restocking_adds_to_on_hand()
    {
        var item = Item(onHand: 2);

        item.Restock(5, Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        item.QuantityOnHand.ShouldBe(7);
        var restocked = item.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StockRestocked>();
        (restocked.ProductId, restocked.Quantity, restocked.QuantityOnHand).ShouldBe((item.Id, 5, 7));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public void Restock_and_reserve_need_a_positive_quantity(int quantity)
    {
        var item = Item();

        item.Restock(quantity, Now).Error.ShouldBe(StockErrors.QuantityNotPositive);
        item.Reserve(OrderId.New(), quantity, Now, Ttl).Error.ShouldBe(StockErrors.QuantityNotPositive);
    }

    [Fact]
    public void Reserving_holds_stock_for_an_order_until_it_expires()
    {
        var item = Item(onHand: 10);
        var orderId = OrderId.New();

        item.Reserve(orderId, 3, Now, Ttl).IsSuccess.ShouldBeTrue();

        item.QuantityOnHand.ShouldBe(10);
        item.QuantityReserved.ShouldBe(3);
        item.QuantityAvailable.ShouldBe(7);
        var reservation = item.Reservations.ShouldHaveSingleItem();
        reservation.OrderId.ShouldBe(orderId);
        reservation.Quantity.ShouldBe(3);
        reservation.ExpiresAt.ShouldBe(Now + Ttl);
        var reserved = item.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StockReserved>();
        reserved.OrderId.ShouldBe(orderId);
        reserved.Quantity.ShouldBe(3);
    }

    [Fact]
    public void Cannot_reserve_more_than_is_available()
    {
        var item = Item(onHand: 5);
        item.Reserve(OrderId.New(), 3, Now, Ttl);
        item.ClearDomainEvents();

        var result = item.Reserve(OrderId.New(), 3, Now, Ttl);

        result.Error.ShouldBe(StockErrors.Insufficient(item.Id, requested: 3, available: 2));
        result.Error.Type.ShouldBe(ErrorType.Conflict);
        item.QuantityReserved.ShouldBe(3);
        item.DomainEvents.ShouldBeEmpty();
    }

    [Fact]
    public void Reserving_the_same_quantity_for_the_same_order_again_is_a_no_op()
    {
        var item = Item();
        var orderId = OrderId.New();
        item.Reserve(orderId, 3, Now, Ttl);
        item.ClearDomainEvents();
        var version = item.Version;

        item.Reserve(orderId, 3, Now.AddMinutes(1), Ttl).IsSuccess.ShouldBeTrue();

        item.QuantityReserved.ShouldBe(3);
        item.DomainEvents.ShouldBeEmpty();
        item.Version.ShouldBe(version);
    }

    [Fact]
    public void Reserving_a_different_quantity_for_an_already_reserved_order_is_a_conflict()
    {
        var item = Item();
        var orderId = OrderId.New();
        item.Reserve(orderId, 3, Now, Ttl);

        item.Reserve(orderId, 4, Now, Ttl).Error.ShouldBe(StockErrors.ReservationMismatch(item.Id, orderId));
    }

    [Fact]
    public void Releasing_returns_reserved_stock()
    {
        var item = Item(onHand: 10);
        var orderId = OrderId.New();
        item.Reserve(orderId, 4, Now, Ttl);
        item.ClearDomainEvents();

        item.Release(orderId, Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        item.QuantityAvailable.ShouldBe(10);
        item.Reservations.ShouldBeEmpty();
        item.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StockReleased>().Quantity.ShouldBe(4);
    }

    [Fact]
    public void Releasing_an_unknown_reservation_is_a_no_op_so_compensations_can_be_retried()
    {
        var item = Item();
        var version = item.Version;

        item.Release(OrderId.New(), Now).IsSuccess.ShouldBeTrue();

        item.DomainEvents.ShouldBeEmpty();
        item.Version.ShouldBe(version);
    }

    [Fact]
    public void Fulfilling_ships_the_reserved_stock()
    {
        var item = Item(onHand: 10);
        var orderId = OrderId.New();
        item.Reserve(orderId, 4, Now, Ttl);
        item.ClearDomainEvents();

        item.Fulfill(orderId, Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();

        item.QuantityOnHand.ShouldBe(6);
        item.QuantityReserved.ShouldBe(0);
        item.QuantityAvailable.ShouldBe(6);
        item.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StockFulfilled>().QuantityOnHand.ShouldBe(6);
    }

    [Fact]
    public void Fulfilling_without_a_reservation_is_not_found()
    {
        var item = Item();
        var orderId = OrderId.New();

        item.Fulfill(orderId, Now).Error.ShouldBe(StockErrors.ReservationNotFound(item.Id, orderId));
    }

    [Fact]
    public void Expiring_removes_only_reservations_past_their_deadline()
    {
        var item = Item(onHand: 10);
        var stale = OrderId.New();
        var fresh = OrderId.New();
        item.Reserve(stale, 2, Now, Ttl);
        item.Reserve(fresh, 3, Now.AddMinutes(10), Ttl);
        item.ClearDomainEvents();

        var expired = item.ExpireReservations(Now + Ttl);

        expired.ShouldBe(1);
        item.Reservations.ShouldHaveSingleItem().OrderId.ShouldBe(fresh);
        item.QuantityAvailable.ShouldBe(7);
        item.DomainEvents.ShouldHaveSingleItem().ShouldBeOfType<StockReservationExpired>().OrderId.ShouldBe(stale);
    }

    [Fact]
    public void Every_state_change_bumps_the_version_used_for_optimistic_concurrency()
    {
        var item = Item();
        var orderId = OrderId.New();
        var versions = new List<int> { item.Version };

        item.Reserve(orderId, 1, Now, Ttl);
        versions.Add(item.Version);
        item.Restock(1, Now);
        versions.Add(item.Version);
        item.Release(orderId, Now);
        versions.Add(item.Version);

        versions.ShouldBe(versions.Order().Distinct());
        versions.Count.ShouldBe(4);
    }
}
