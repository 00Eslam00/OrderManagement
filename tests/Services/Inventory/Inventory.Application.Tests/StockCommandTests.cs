using BuildingBlocks.Domain;
using Inventory.Application.Abstractions;
using Inventory.Application.Stock;
using Inventory.Domain.Stock;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Inventory.Application.Tests;

internal sealed class InMemoryStockItems : IStockItemRepository
{
    public Dictionary<ProductId, StockItem> Items { get; } = [];

    public Task<StockItem?> GetAsync(ProductId productId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Items.GetValueOrDefault(productId));

    public Task<IReadOnlyList<StockItem>> GetManyAsync(IReadOnlyCollection<ProductId> productIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockItem>>([.. productIds.Where(Items.ContainsKey).Select(id => Items[id])]);

    public Task<IReadOnlyList<StockItem>> GetByReservationAsync(OrderId orderId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockItem>>([.. Items.Values.Where(i => i.Reservations.Any(r => r.OrderId == orderId))]);

    public Task<IReadOnlyList<StockItem>> GetWithExpiredReservationsAsync(DateTimeOffset now, int max, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StockItem>>([.. Items.Values.Where(i => i.Reservations.Any(r => r.ExpiresAt <= now)).Take(max)]);

    public void Add(StockItem item) => Items.Add(item.Id, item);
}

public sealed class StockCommandTests
{
    private static readonly DateTimeOffset Start = new(2026, 11, 7, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(15);

    private readonly InMemoryStockItems _items = new();
    private readonly FakeTimeProvider _clock = new(Start);
    private readonly IOptions<InventoryOptions> _options = Options.Create(new InventoryOptions { ReservationTtl = Ttl });

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private StockItem Stock(int onHand)
    {
        var item = StockItem.Create(ProductId.New(), onHand, Start).Value;
        _items.Add(item);
        return item;
    }

    private Task<Result> Reserve(Guid orderId, params (StockItem Item, int Quantity)[] lines) =>
        new ReserveStockHandler(_items, _clock, _options).Handle(
            new ReserveStock(orderId, [.. lines.Select(l => new ReserveStockLine(l.Item.Id.Value, l.Quantity))]), Ct);

    [Fact]
    public async Task Creates_a_stock_item()
    {
        var productId = Guid.NewGuid();

        var result = await new CreateStockItemHandler(_items, _clock).Handle(new CreateStockItem(productId, 5), Ct);

        result.IsSuccess.ShouldBeTrue();
        _items.Items[new ProductId(productId)].QuantityOnHand.ShouldBe(5);
    }

    [Fact]
    public async Task Creating_a_second_stock_item_for_a_product_is_a_conflict()
    {
        var existing = Stock(1);

        var result = await new CreateStockItemHandler(_items, _clock).Handle(new CreateStockItem(existing.Id.Value, 5), Ct);

        result.Error.ShouldBe(StockErrors.AlreadyExists(existing.Id));
    }

    [Fact]
    public async Task Restocks_an_existing_item_and_rejects_unknown_products()
    {
        var item = Stock(1);
        var handler = new RestockItemHandler(_items, _clock);

        (await handler.Handle(new RestockItem(item.Id.Value, 4), Ct)).IsSuccess.ShouldBeTrue();
        item.QuantityOnHand.ShouldBe(5);

        var unknown = Guid.NewGuid();
        (await handler.Handle(new RestockItem(unknown, 4), Ct)).Error.ShouldBe(StockErrors.NotFound(new ProductId(unknown)));
    }

    [Fact]
    public async Task Reserves_every_line_with_the_configured_time_to_live()
    {
        var keyboard = Stock(10);
        var mouse = Stock(10);
        var orderId = Guid.NewGuid();

        (await Reserve(orderId, (keyboard, 2), (mouse, 3))).IsSuccess.ShouldBeTrue();

        keyboard.QuantityAvailable.ShouldBe(8);
        mouse.QuantityAvailable.ShouldBe(7);
        keyboard.Reservations.ShouldHaveSingleItem().ExpiresAt.ShouldBe(Start + Ttl);
    }

    [Fact]
    public async Task Reserving_an_unknown_product_is_not_found()
    {
        var known = Stock(10);
        var unknown = Guid.NewGuid();

        var result = await new ReserveStockHandler(_items, _clock, _options).Handle(
            new ReserveStock(Guid.NewGuid(), [new ReserveStockLine(known.Id.Value, 1), new ReserveStockLine(unknown, 1)]), Ct);

        result.Error.ShouldBe(StockErrors.NotFound(new ProductId(unknown)));
    }

    [Fact]
    public async Task Reserving_fails_with_the_first_shortage()
    {
        var plenty = Stock(10);
        var scarce = Stock(1);

        var result = await Reserve(Guid.NewGuid(), (plenty, 2), (scarce, 5));

        result.Error.ShouldBe(StockErrors.Insufficient(scarce.Id, 5, 1));
    }

    [Fact]
    public async Task Releases_an_orders_reservations_across_items_and_tolerates_repeats()
    {
        var keyboard = Stock(10);
        var mouse = Stock(10);
        var orderId = Guid.NewGuid();
        await Reserve(orderId, (keyboard, 2), (mouse, 3));
        var handler = new ReleaseStockHandler(_items, _clock);

        (await handler.Handle(new ReleaseStock(orderId), Ct)).IsSuccess.ShouldBeTrue();
        (await handler.Handle(new ReleaseStock(orderId), Ct)).IsSuccess.ShouldBeTrue();

        keyboard.QuantityAvailable.ShouldBe(10);
        mouse.QuantityAvailable.ShouldBe(10);
    }

    [Fact]
    public async Task Fulfills_an_orders_reservations()
    {
        var keyboard = Stock(10);
        var orderId = Guid.NewGuid();
        await Reserve(orderId, (keyboard, 2));

        (await new FulfillStockHandler(_items, _clock).Handle(new FulfillStock(orderId), Ct)).IsSuccess.ShouldBeTrue();

        keyboard.QuantityOnHand.ShouldBe(8);
        keyboard.QuantityReserved.ShouldBe(0);
    }

    [Fact]
    public async Task Fulfilling_an_order_without_reservations_is_not_found()
    {
        var orderId = Guid.NewGuid();

        var result = await new FulfillStockHandler(_items, _clock).Handle(new FulfillStock(orderId), Ct);

        result.Error.ShouldBe(ReservationErrors.NoneForOrder(new OrderId(orderId)));
    }

    [Fact]
    public async Task Expires_reservations_older_than_their_time_to_live()
    {
        var keyboard = Stock(10);
        await Reserve(Guid.NewGuid(), (keyboard, 2));
        await Reserve(Guid.NewGuid(), (keyboard, 3));
        var handler = new ExpireReservationsHandler(_items, _clock);

        (await handler.Handle(new ExpireReservations(), Ct)).Value.ShouldBe(0);

        _clock.Advance(Ttl);
        (await handler.Handle(new ExpireReservations(), Ct)).Value.ShouldBe(2);
        keyboard.QuantityAvailable.ShouldBe(10);
    }
}

public sealed class StockValidatorTests
{
    [Fact]
    public void Reserve_rejects_empty_order_and_items()
    {
        var errors = new ReserveStockValidator().Validate(new ReserveStock(Guid.Empty, [])).Errors.Select(e => e.PropertyName);

        errors.ShouldBe(["OrderId", "Items"], ignoreOrder: true);
    }

    [Fact]
    public void Reserve_rejects_the_same_product_twice()
    {
        var productId = Guid.NewGuid();

        var result = new ReserveStockValidator().Validate(
            new ReserveStock(Guid.NewGuid(), [new ReserveStockLine(productId, 1), new ReserveStockLine(productId, 2)]));

        result.Errors.ShouldContain(e => e.PropertyName == "Items" && e.ErrorMessage.Contains("once", StringComparison.Ordinal));
    }

    [Fact]
    public void Reserve_rejects_invalid_lines()
    {
        var result = new ReserveStockValidator().Validate(new ReserveStock(Guid.NewGuid(), [new ReserveStockLine(Guid.Empty, 0)]));

        result.Errors.Select(e => e.PropertyName).ShouldBe(["Items[0].ProductId", "Items[0].Quantity"], ignoreOrder: true);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    public void Create_allows_zero_but_not_negative_stock(int quantity, bool valid)
    {
        new CreateStockItemValidator().Validate(new CreateStockItem(Guid.NewGuid(), quantity)).IsValid.ShouldBe(valid);
    }
}
