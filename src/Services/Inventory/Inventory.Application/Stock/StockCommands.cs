using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using FluentValidation;
using Inventory.Application.Abstractions;
using Inventory.Domain.Stock;
using Microsoft.Extensions.Options;

namespace Inventory.Application.Stock;

// ---------- CreateStockItem ----------

public sealed record CreateStockItem(Guid ProductId, int InitialQuantity) : ICommand;

internal sealed class CreateStockItemValidator : AbstractValidator<CreateStockItem>
{
    public CreateStockItemValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.InitialQuantity).InclusiveBetween(0, 1_000_000);
    }
}

internal sealed class CreateStockItemHandler(IStockItemRepository items, TimeProvider clock) : ICommandHandler<CreateStockItem>
{
    public async Task<Result> Handle(CreateStockItem request, CancellationToken cancellationToken)
    {
        var productId = new ProductId(request.ProductId);
        if (await items.GetAsync(productId, cancellationToken).ConfigureAwait(false) is not null)
        {
            return StockErrors.AlreadyExists(productId);
        }

        var item = StockItem.Create(productId, request.InitialQuantity, clock.GetUtcNow());
        if (item.IsFailure)
        {
            return item.Error;
        }

        items.Add(item.Value);
        return Result.Success();
    }
}

// ---------- RestockItem ----------

public sealed record RestockItem(Guid ProductId, int Quantity) : ICommand, IRetryOnConcurrencyConflict;

internal sealed class RestockItemValidator : AbstractValidator<RestockItem>
{
    public RestockItemValidator()
    {
        RuleFor(x => x.ProductId).NotEmpty();
        RuleFor(x => x.Quantity).InclusiveBetween(1, 1_000_000);
    }
}

internal sealed class RestockItemHandler(IStockItemRepository items, TimeProvider clock) : ICommandHandler<RestockItem>
{
    public async Task<Result> Handle(RestockItem request, CancellationToken cancellationToken)
    {
        var productId = new ProductId(request.ProductId);
        var item = await items.GetAsync(productId, cancellationToken).ConfigureAwait(false);
        return item is null ? StockErrors.NotFound(productId) : item.Restock(request.Quantity, clock.GetUtcNow());
    }
}

// ---------- ReserveStock ----------

public sealed record ReserveStockLine(Guid ProductId, int Quantity);

/// <summary>
/// All-or-nothing reservation of every line of an order. On any failure the handler returns early, nothing is
/// committed, and the in-memory changes die with the request scope. Retried on concurrency conflicts, so racing
/// requests re-check availability against fresh stock instead of overselling.
/// </summary>
public sealed record ReserveStock(Guid OrderId, IReadOnlyList<ReserveStockLine> Items) : ICommand, IRetryOnConcurrencyConflict;

internal sealed class ReserveStockValidator : AbstractValidator<ReserveStock>
{
    public ReserveStockValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.Items).NotEmpty()
            .Must(items => items.Count <= 50).WithMessage("An order can reserve at most 50 products.")
            .Must(items => items.Select(i => i.ProductId).Distinct().Count() == items.Count)
            .WithMessage("Each product may appear only once.");
        RuleForEach(x => x.Items).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, 1000);
        });
    }
}

internal sealed class ReserveStockHandler(IStockItemRepository items, TimeProvider clock, IOptions<InventoryOptions> options)
    : ICommandHandler<ReserveStock>
{
    public async Task<Result> Handle(ReserveStock request, CancellationToken cancellationToken)
    {
        var productIds = request.Items.Select(i => new ProductId(i.ProductId)).ToList();
        var stock = (await items.GetManyAsync(productIds, cancellationToken).ConfigureAwait(false)).ToDictionary(s => s.Id);

        var missing = productIds.FirstOrDefault(id => !stock.ContainsKey(id));
        if (missing != default)
        {
            return StockErrors.NotFound(missing);
        }

        var orderId = new OrderId(request.OrderId);
        var now = clock.GetUtcNow();
        foreach (var line in request.Items)
        {
            var reserved = stock[new ProductId(line.ProductId)].Reserve(orderId, line.Quantity, now, options.Value.ReservationTtl);
            if (reserved.IsFailure)
            {
                return reserved;
            }
        }

        return Result.Success();
    }
}

// ---------- ReleaseStock ----------

/// <summary>Compensation: frees everything held for an order. Idempotent.</summary>
public sealed record ReleaseStock(Guid OrderId) : ICommand, IRetryOnConcurrencyConflict;

internal sealed class ReleaseStockValidator : AbstractValidator<ReleaseStock>
{
    public ReleaseStockValidator() => RuleFor(x => x.OrderId).NotEmpty();
}

internal sealed class ReleaseStockHandler(IStockItemRepository items, TimeProvider clock) : ICommandHandler<ReleaseStock>
{
    public async Task<Result> Handle(ReleaseStock request, CancellationToken cancellationToken)
    {
        var orderId = new OrderId(request.OrderId);
        var now = clock.GetUtcNow();

        foreach (var item in await items.GetByReservationAsync(orderId, cancellationToken).ConfigureAwait(false))
        {
            item.Release(orderId, now);
        }

        return Result.Success();
    }
}

// ---------- FulfillStock ----------

public sealed record FulfillStock(Guid OrderId) : ICommand, IRetryOnConcurrencyConflict;

internal sealed class FulfillStockValidator : AbstractValidator<FulfillStock>
{
    public FulfillStockValidator() => RuleFor(x => x.OrderId).NotEmpty();
}

internal sealed class FulfillStockHandler(IStockItemRepository items, TimeProvider clock) : ICommandHandler<FulfillStock>
{
    public async Task<Result> Handle(FulfillStock request, CancellationToken cancellationToken)
    {
        var orderId = new OrderId(request.OrderId);
        var reserved = await items.GetByReservationAsync(orderId, cancellationToken).ConfigureAwait(false);
        if (reserved.Count == 0)
        {
            return ReservationErrors.NoneForOrder(orderId);
        }

        var now = clock.GetUtcNow();
        foreach (var item in reserved)
        {
            var fulfilled = item.Fulfill(orderId, now);
            if (fulfilled.IsFailure)
            {
                return fulfilled;
            }
        }

        return Result.Success();
    }
}

// ---------- ExpireReservations ----------

/// <summary>Run periodically by a background worker. Returns how many reservations expired.</summary>
public sealed record ExpireReservations(int BatchSize = 100) : ICommand<int>, IRetryOnConcurrencyConflict;

internal sealed class ExpireReservationsHandler(IStockItemRepository items, TimeProvider clock) : ICommandHandler<ExpireReservations, int>
{
    public async Task<Result<int>> Handle(ExpireReservations request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var stale = await items.GetWithExpiredReservationsAsync(now, request.BatchSize, cancellationToken).ConfigureAwait(false);
        return stale.Sum(item => item.ExpireReservations(now));
    }
}
