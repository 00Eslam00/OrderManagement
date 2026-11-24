using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Web;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Ordering.Application.Orders.Commands;
using Ordering.Application.Orders.Queries;

namespace Ordering.Api.Endpoints;

/// <summary>The customer is the caller (JWT <c>sub</c>), never a field the client could forge.</summary>
internal sealed record PlaceOrderRequest(ShippingAddressDto ShippingAddress, IReadOnlyList<PlaceOrderLine> Lines);

internal sealed record PlaceOrderResponse(Guid Id);

internal sealed record CancelOrderRequest(string Reason);

internal static class OrderEndpoints
{
    public const string Route = "/api/v1/orders";

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var orders = app.MapGroup(Route).WithTags("Orders");

        orders.MapPost("/", PlaceOrder)
            .WithName(nameof(PlaceOrder))
            .WithSummary("Place an order")
            .WithDescription("Send an Idempotency-Key header to make retries safe: the same key and body return the original order.")
            .Produces<PlaceOrderResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status409Conflict);

        orders.MapGet("/{id:guid}", GetOrder)
            .WithName(nameof(GetOrder))
            .WithSummary("Get an order with its lines")
            .Produces<OrderDetailsDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        orders.MapGet("/", GetCustomerOrders)
            .WithName(nameof(GetCustomerOrders))
            .WithSummary("List your orders, newest first (staff: pass customerId). Served from the read model")
            .ProducesValidationProblem();

        orders.MapPost("/{id:guid}/cancel", CancelOrder)
            .WithName(nameof(CancelOrder))
            .WithSummary("Cancel an order that hasn't shipped")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }

    private static async Task<IResult> PlaceOrder(
        PlaceOrderRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        ICurrentUser user,
        ISender sender,
        CancellationToken cancellationToken)
    {
        var command = new PlaceOrder(user.Id!.Value, request.ShippingAddress, request.Lines ?? [], idempotencyKey);
        var result = await sender.Send(command, cancellationToken);

        return result.IsSuccess
            ? Results.Created($"{Route}/{result.Value}", new PlaceOrderResponse(result.Value))
            : result.Error.ToProblem();
    }

    private static async Task<IResult> GetOrder(Guid id, ISender sender, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new GetOrderById(id), cancellationToken);
        return result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();
    }

    private static async Task<IResult> GetCustomerOrders(
        Guid? customerId,
        ISender sender,
        CancellationToken cancellationToken,
        int page = 1,
        int pageSize = 20)
    {
        var result = await sender.Send(new GetCustomerOrders(customerId, page, pageSize), cancellationToken);
        return result.IsSuccess ? Results.Ok(result.Value) : result.Error.ToProblem();
    }

    private static async Task<IResult> CancelOrder(Guid id, CancelOrderRequest request, ISender sender, CancellationToken cancellationToken)
    {
        var result = await sender.Send(new CancelOrder(id, request.Reason), cancellationToken);
        return result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
    }
}
