using BuildingBlocks.Contracts;

namespace Contracts.Payment;

/// <summary>Authorize the order total. Idempotent per order: a repeat gets the original outcome again.</summary>
[Message("payment.authorize-payment", MessageKind.Command)]
public sealed record AuthorizePayment(Guid OrderId, Guid CustomerId, decimal Amount, string Currency);

/// <summary>Compensation: refund the order's authorized payment, if any. Idempotent.</summary>
[Message("payment.refund-payment", MessageKind.Command)]
public sealed record RefundPayment(Guid OrderId);

[Message("payment.payment-authorized", MessageKind.Event)]
public sealed record PaymentAuthorized(Guid OrderId, Guid PaymentId);

[Message("payment.payment-declined", MessageKind.Event)]
public sealed record PaymentDeclined(Guid OrderId, string Reason);

[Message("payment.payment-refunded", MessageKind.Event)]
public sealed record PaymentRefunded(Guid OrderId, Guid PaymentId);
