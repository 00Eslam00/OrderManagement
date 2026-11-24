using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Payment.Api.Data;
using Payment.Api.Domain;

namespace Payment.Api.Features;

public sealed record PaymentDto(
    Guid Id,
    Guid OrderId,
    decimal Amount,
    string Currency,
    string Status,
    string? DeclineReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record GetPayment(Guid OrderId) : IQuery<PaymentDto>;

/// <summary>Customers see payments for their own orders only; others look missing. Staff see all.</summary>
internal sealed class GetPaymentHandler(PaymentDbContext db, ICurrentUser user) : IQueryHandler<GetPayment, PaymentDto>
{
    public async Task<Result<PaymentDto>> Handle(GetPayment request, CancellationToken cancellationToken)
    {
        var isStaff = user.IsStaff();
        var userId = user.Id;
        var payment = await db.Payments.AsNoTracking()
            .Where(p => p.OrderId == request.OrderId)
            .Where(p => isStaff || p.CustomerId == userId)
            .Select(p => new PaymentDto(p.Id, p.OrderId, p.Amount, p.Currency, p.Status.ToString(), p.DeclineReason, p.CreatedAt, p.UpdatedAt))
            .FirstOrDefaultAsync(cancellationToken);

        return payment is null ? PaymentErrors.NotFound(request.OrderId) : payment;
    }
}

internal static class PaymentEndpoints
{
    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/v1/payments/{orderId:guid}", async (Guid orderId, ISender sender, CancellationToken ct) =>
                (await sender.Send(new GetPayment(orderId), ct)).Match(Results.Ok))
            .WithTags("Payments")
            .WithName(nameof(GetPayment))
            .WithSummary("The payment for an order (authorized, declined or refunded)")
            .Produces<PaymentDto>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }
}
