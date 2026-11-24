using BuildingBlocks.Web;
using Inventory.Application.Stock;
using MediatR;

namespace Inventory.Api.Endpoints;

internal sealed record CreateStockRequest(Guid ProductId, int InitialQuantity);

internal sealed record RestockRequest(int Quantity);

internal sealed record ReserveStockRequest(Guid OrderId, IReadOnlyList<ReserveStockLine> Items);

internal static class InventoryEndpoints
{
    public static IEndpointRouteBuilder MapInventoryEndpoints(this IEndpointRouteBuilder app)
    {
        // Operations API: admins only. Customers never touch stock directly; the order saga does, over RabbitMQ.
        var stock = app.MapGroup("/api/v1/stock").WithTags("Stock").RequireAuthorization(AuthorizationPolicies.Admin);

        stock.MapPost("/", async (CreateStockRequest request, ISender sender, CancellationToken ct) =>
                (await sender.Send(new CreateStockItem(request.ProductId, request.InitialQuantity), ct))
                    .Match(() => Results.Created($"/api/v1/stock/{request.ProductId}", null)))
            .WithName("CreateStockItem")
            .WithSummary("Start tracking stock for a product")
            .Produces(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        stock.MapGet("/{productId:guid}", async (Guid productId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetStockItem(productId), ct)).Match(Results.Ok))
            .WithName("GetStockItem")
            .WithSummary("Stock levels and active reservations for a product")
            .Produces<StockItemDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        stock.MapPost("/{productId:guid}/restock", async (Guid productId, RestockRequest request, ISender sender, CancellationToken ct) =>
                (await sender.Send(new RestockItem(productId, request.Quantity), ct)).Match(Results.NoContent))
            .WithName("RestockItem")
            .WithSummary("Add received goods to stock on hand")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        // Reservations are driven by the order saga over RabbitMQ from Phase 3; these endpoints expose the same
        // commands for operations and testing.
        var reservations = app.MapGroup("/api/v1/reservations").WithTags("Reservations").RequireAuthorization(AuthorizationPolicies.Admin);

        reservations.MapPost("/", async (ReserveStockRequest request, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ReserveStock(request.OrderId, request.Items ?? []), ct)).Match(Results.NoContent))
            .WithName("ReserveStock")
            .WithSummary("Reserve every line of an order, all or nothing (idempotent per order)")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        reservations.MapDelete("/{orderId:guid}", async (Guid orderId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new ReleaseStock(orderId), ct)).Match(Results.NoContent))
            .WithName("ReleaseStock")
            .WithSummary("Release an order's reservations (idempotent)")
            .Produces(StatusCodes.Status204NoContent);

        reservations.MapPost("/{orderId:guid}/fulfill", async (Guid orderId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new FulfillStock(orderId), ct)).Match(Results.NoContent))
            .WithName("FulfillStock")
            .WithSummary("Ship an order's reserved stock: reduces on hand")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
