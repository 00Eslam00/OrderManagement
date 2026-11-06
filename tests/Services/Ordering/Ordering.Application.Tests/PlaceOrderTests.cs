using BuildingBlocks.Domain;
using Microsoft.Extensions.Time.Testing;
using Ordering.Application.Abstractions;
using Ordering.Application.Orders.Commands;
using Ordering.Domain.Orders;

namespace Ordering.Application.Tests;

public sealed class PlaceOrderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryOrderRepository _orders = new();
    private readonly InMemoryIdempotencyStore _idempotency = new();
    private readonly PlaceOrderHandler _handler;

    public PlaceOrderTests() => _handler = new PlaceOrderHandler(_orders, _idempotency, new FakeTimeProvider(Now));

    internal static PlaceOrder ValidCommand(Guid? customerId = null, string? idempotencyKey = null) => new(
        customerId ?? Guid.NewGuid(),
        new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
        [
            new PlaceOrderLine(Guid.NewGuid(), "Keyboard", 49.99m, "USD", 2),
            new PlaceOrderLine(Guid.NewGuid(), "Mouse", 19.99m, "USD", 1),
        ],
        idempotencyKey);

    private Task<Result<Guid>> Handle(PlaceOrder command) => _handler.Handle(command, TestContext.Current.CancellationToken);

    [Fact]
    public async Task Places_a_pending_order_and_returns_its_id()
    {
        var command = ValidCommand();

        var result = await Handle(command);

        var order = _orders.Orders[new OrderId(result.Value)];
        order.CustomerId.Value.ShouldBe(command.CustomerId);
        order.Status.ShouldBe(OrderStatus.Pending);
        order.PlacedAt.ShouldBe(Now);
        order.Lines.Count.ShouldBe(2);
        order.Total.ShouldBe(Money.Create(119.97m, "USD").Value);
        order.ShippingAddress.City.ShouldBe("Cairo");
    }

    [Fact]
    public async Task Returns_domain_errors_and_stores_nothing()
    {
        var command = ValidCommand() with
        {
            Lines = [new PlaceOrderLine(Guid.NewGuid(), "A", 1m, "USD", 1), new PlaceOrderLine(Guid.NewGuid(), "B", 1m, "EUR", 1)],
        };

        var result = await Handle(command);

        result.Error.ShouldBe(OrderErrors.MixedCurrencies);
        _orders.Orders.ShouldBeEmpty();
    }

    [Fact]
    public async Task Returns_value_object_errors()
    {
        var command = ValidCommand() with { Lines = [new PlaceOrderLine(Guid.NewGuid(), "A", 1m, "XX1", 1)] };

        (await Handle(command)).Error.ShouldBe(MoneyErrors.InvalidCurrency);
    }

    [Fact]
    public async Task Repeating_a_request_with_the_same_idempotency_key_returns_the_original_order()
    {
        var command = ValidCommand(idempotencyKey: "key-1");

        var first = await Handle(command);
        var second = await Handle(command);

        second.Value.ShouldBe(first.Value);
        _orders.Orders.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Reusing_an_idempotency_key_with_a_different_payload_is_a_conflict()
    {
        var command = ValidCommand(idempotencyKey: "key-1");
        await Handle(command);

        var result = await Handle(command with { Lines = [new PlaceOrderLine(Guid.NewGuid(), "Other", 1m, "USD", 1)] });

        result.Error.ShouldBe(IdempotencyErrors.KeyReusedWithDifferentRequest);
        _orders.Orders.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Idempotency_keys_are_scoped_per_customer()
    {
        var first = await Handle(ValidCommand(idempotencyKey: "same-key"));
        var second = await Handle(ValidCommand(idempotencyKey: "same-key"));

        second.Value.ShouldNotBe(first.Value);
        _orders.Orders.Count.ShouldBe(2);
    }
}

public sealed class PlaceOrderValidatorTests
{
    private readonly PlaceOrderValidator _validator = new();

    [Fact]
    public void Accepts_a_valid_command()
    {
        _validator.Validate(PlaceOrderTests.ValidCommand()).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Rejects_missing_customer_and_lines()
    {
        var command = PlaceOrderTests.ValidCommand() with { CustomerId = Guid.Empty, Lines = [] };

        var errors = _validator.Validate(command).Errors.Select(e => e.PropertyName);

        errors.ShouldBe(["CustomerId", "Lines"], ignoreOrder: true);
    }

    [Fact]
    public void Rejects_invalid_lines_with_indexed_property_names()
    {
        var command = PlaceOrderTests.ValidCommand() with
        {
            Lines = [new PlaceOrderLine(Guid.Empty, "", -1m, "US", 0)],
        };

        var errors = _validator.Validate(command).Errors.Select(e => e.PropertyName).ToList();

        errors.ShouldBe(
            ["Lines[0].ProductId", "Lines[0].ProductName", "Lines[0].UnitPrice", "Lines[0].Currency", "Lines[0].Quantity"],
            ignoreOrder: true);
    }

    [Fact]
    public void Rejects_overlong_idempotency_key()
    {
        var command = PlaceOrderTests.ValidCommand(idempotencyKey: new string('k', 101));

        _validator.Validate(command).Errors.ShouldContain(e => e.PropertyName == "IdempotencyKey");
    }
}
