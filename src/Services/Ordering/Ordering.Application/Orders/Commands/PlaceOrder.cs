using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using FluentValidation;
using Ordering.Application.Abstractions;
using Ordering.Domain.Orders;

namespace Ordering.Application.Orders.Commands;

public sealed record ShippingAddressDto(string Street, string City, string PostalCode, string Country);

public sealed record PlaceOrderLine(Guid ProductId, string ProductName, decimal UnitPrice, string Currency, int Quantity);

/// <summary>
/// Places a new order. Until the Catalog service exists (Phase 2), the caller supplies the price snapshot.
/// Until Identity exists (Phase 5), the caller supplies the customer id.
/// </summary>
public sealed record PlaceOrder(
    Guid CustomerId,
    ShippingAddressDto ShippingAddress,
    IReadOnlyList<PlaceOrderLine> Lines,
    string? IdempotencyKey = null) : ICommand<Guid>;

internal sealed class PlaceOrderValidator : AbstractValidator<PlaceOrder>
{
    public const int MaxLines = 50;

    public PlaceOrderValidator()
    {
        RuleFor(x => x.CustomerId).NotEmpty();
        RuleFor(x => x.IdempotencyKey).MaximumLength(100);

        RuleFor(x => x.ShippingAddress).NotNull().DependentRules(() =>
        {
            RuleFor(x => x.ShippingAddress.Street).NotEmpty().MaximumLength(200);
            RuleFor(x => x.ShippingAddress.City).NotEmpty().MaximumLength(100);
            RuleFor(x => x.ShippingAddress.PostalCode).NotEmpty().MaximumLength(20);
            RuleFor(x => x.ShippingAddress.Country).NotEmpty().MaximumLength(60);
        });

        RuleFor(x => x.Lines).NotEmpty().Must(l => l.Count <= MaxLines)
            .WithMessage($"An order can have at most {MaxLines} lines.");

        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.ProductName).NotEmpty().MaximumLength(200);
            line.RuleFor(l => l.UnitPrice).GreaterThanOrEqualTo(0);
            line.RuleFor(l => l.Currency).NotEmpty().Length(3);
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, 1000);
        });
    }
}

internal sealed class PlaceOrderHandler(IOrderRepository orders, IIdempotencyStore idempotency, TimeProvider clock)
    : ICommandHandler<PlaceOrder, Guid>
{
    public async Task<Result<Guid>> Handle(PlaceOrder request, CancellationToken cancellationToken)
    {
        string? key = null;
        string? requestHash = null;

        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            // Keys are scoped per customer so two customers can't collide or probe each other's orders.
            key = $"place-order:{request.CustomerId}:{request.IdempotencyKey}";
            requestHash = Hash(request with { IdempotencyKey = null });

            var previous = await idempotency.FindAsync(key, cancellationToken).ConfigureAwait(false);
            if (previous is not null)
            {
                return previous.RequestHash == requestHash
                    ? previous.ResultId
                    : IdempotencyErrors.KeyReusedWithDifferentRequest;
            }
        }

        var address = Address.Create(
            request.ShippingAddress.Street, request.ShippingAddress.City,
            request.ShippingAddress.PostalCode, request.ShippingAddress.Country);
        if (address.IsFailure)
        {
            return address.Error;
        }

        var lines = new List<OrderLineDraft>(request.Lines.Count);
        foreach (var line in request.Lines)
        {
            var price = Money.Create(line.UnitPrice, line.Currency);
            if (price.IsFailure)
            {
                return price.Error;
            }

            var quantity = Quantity.Create(line.Quantity);
            if (quantity.IsFailure)
            {
                return quantity.Error;
            }

            lines.Add(new OrderLineDraft(new ProductId(line.ProductId), line.ProductName, price.Value, quantity.Value));
        }

        var now = clock.GetUtcNow();
        var order = Order.Place(new CustomerId(request.CustomerId), address.Value, lines, now);
        if (order.IsFailure)
        {
            return order.Error;
        }

        orders.Add(order.Value);

        if (key is not null)
        {
            idempotency.Add(new IdempotencyRecord(key, requestHash!, order.Value.Id.Value, now));
        }

        return order.Value.Id.Value;
    }

    private static string Hash(PlaceOrder request) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(request))));
}
