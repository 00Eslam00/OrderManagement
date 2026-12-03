using BuildingBlocks.Application.Messaging.Integration;
using Contracts.Payment;
using Microsoft.EntityFrameworkCore;
using Payment.Api.Data;
using Payment.Api.Domain;
using Payment.Api.Gateway;

namespace Payment.Api.Messaging;

/// <summary>
/// Payment's side of the order saga. Authorization is idempotent per order: a repeat (redelivery, saga retry)
/// replays the recorded outcome and never charges twice. Runs inside the consumer's transaction, which saves.
/// </summary>
internal sealed class PaymentMessageHandler(PaymentDbContext db, IPaymentGateway gateway, IMessageOutbox outbox, TimeProvider clock)
    : IIntegrationMessageHandler<AuthorizePayment>,
      IIntegrationMessageHandler<RefundPayment>
{
    public async Task Handle(AuthorizePayment message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.OrderId == message.OrderId, cancellationToken)
            ?? await Charge(message, cancellationToken);

        switch (payment.Status)
        {
            case PaymentStatus.Authorized:
                outbox.Publish(new PaymentAuthorized(message.OrderId, payment.Id));
                break;
            case PaymentStatus.Declined:
                outbox.Publish(new PaymentDeclined(message.OrderId, payment.DeclineReason ?? "Declined"));
                break;

            // Refunded: the saga already gave up on this order; nothing to report.
        }
    }

    public async Task Handle(RefundPayment message, MessageContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var payment = await db.Payments.FirstOrDefaultAsync(p => p.OrderId == message.OrderId, cancellationToken);
        if (payment is not { Status: PaymentStatus.Authorized })
        {
            return; // nothing charged, declined, or already refunded
        }

        await gateway.RefundAsync(payment.GatewayReference!, cancellationToken);
        payment.Refund(clock.GetUtcNow());
        outbox.Publish(new PaymentRefunded(message.OrderId, payment.Id));
    }

    private async Task<OrderPayment> Charge(AuthorizePayment message, CancellationToken cancellationToken)
    {
        var result = await gateway.AuthorizeAsync(message.OrderId, message.CustomerId, message.Amount, message.Currency, cancellationToken);
        var now = clock.GetUtcNow();

        var payment = result.Approved
            ? OrderPayment.Authorized(message.OrderId, message.CustomerId, message.Amount, message.Currency, result.Reference!, now)
            : OrderPayment.Declined(message.OrderId, message.CustomerId, message.Amount, message.Currency, result.DeclineReason!, now);

        db.Payments.Add(payment);
        return payment;
    }
}
