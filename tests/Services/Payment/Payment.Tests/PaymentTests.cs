using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Persistence;
using Contracts.Payment;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Payment.Api.Data;
using Payment.Api.Domain;
using Payment.Api.Gateway;
using Payment.Api.Messaging;

namespace Payment.Tests;

internal sealed class RecordingOutbox : IMessageOutbox
{
    public List<object> Published { get; } = [];

    public void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class => Published.Add(message);

    public void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class => throw new InvalidOperationException("Payment only replies with events.");

    public void Stream<TEvent>(TEvent message, string partitionKey, Guid? correlationId = null)
        where TEvent : class => throw new InvalidOperationException("Not used by this service.");
}

public sealed class PaymentDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_authorized_payment_can_be_refunded_once()
    {
        var payment = OrderPayment.Authorized(Guid.NewGuid(), Guid.NewGuid(), 20m, "USD", "SIM-1", Now);

        payment.Refund(Now.AddMinutes(1)).IsSuccess.ShouldBeTrue();
        payment.Status.ShouldBe(PaymentStatus.Refunded);
        payment.Refund(Now.AddMinutes(2)).IsSuccess.ShouldBeTrue(); // idempotent
        payment.UpdatedAt.ShouldBe(Now.AddMinutes(1));
    }

    [Fact]
    public void A_declined_payment_has_nothing_to_refund()
    {
        var payment = OrderPayment.Declined(Guid.NewGuid(), Guid.NewGuid(), 20m, "USD", "card expired", Now);

        payment.Status.ShouldBe(PaymentStatus.Declined);
        payment.DeclineReason.ShouldBe("card expired");
        payment.Refund(Now).Error.ShouldBe(PaymentErrors.NotRefundable);
    }
}

public sealed class SimulatedGatewayTests
{
    private static SimulatedPaymentGateway Gateway(decimal limit = 1000m, params Guid[] blocked) =>
        new(Options.Create(new PaymentGatewayOptions { DeclineAmountsAbove = limit, DeclinedCustomerIds = [.. blocked] }));

    [Fact]
    public async Task Approves_amounts_within_the_limit_with_a_reference()
    {
        var result = await Gateway().AuthorizeAsync(Guid.NewGuid(), Guid.NewGuid(), 999.99m, "USD", TestContext.Current.CancellationToken);

        result.Approved.ShouldBeTrue();
        result.Reference.ShouldStartWith("SIM-");
    }

    [Fact]
    public async Task Declines_amounts_over_the_limit()
    {
        var result = await Gateway(limit: 1000m).AuthorizeAsync(Guid.NewGuid(), Guid.NewGuid(), 1000.01m, "USD", TestContext.Current.CancellationToken);

        result.Approved.ShouldBeFalse();
        result.DeclineReason.ShouldBe("Amount exceeds the card limit");
    }

    [Fact]
    public async Task Declines_blocked_customers()
    {
        var customer = Guid.NewGuid();

        var result = await Gateway(blocked: customer).AuthorizeAsync(Guid.NewGuid(), customer, 1m, "USD", TestContext.Current.CancellationToken);

        result.DeclineReason.ShouldBe("Card declined by issuer");
    }
}

public sealed class PaymentMessageHandlerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

    private readonly PaymentDbContext _db = new(
        new DbContextOptionsBuilder<PaymentDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        NullDomainEventDispatcher.Instance);

    private readonly RecordingOutbox _outbox = new();
    private readonly PaymentMessageHandler _handler;

    public PaymentMessageHandlerTests()
    {
        var gateway = new SimulatedPaymentGateway(Options.Create(new PaymentGatewayOptions { DeclineAmountsAbove = 1000m }));
        _handler = new PaymentMessageHandler(_db, gateway, _outbox, new FakeTimeProvider(Now));
    }

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessageContext Context => new(Guid.NewGuid(), null, null);

    [Fact]
    public async Task Authorizes_and_records_the_payment()
    {
        var orderId = Guid.NewGuid();

        await _handler.Handle(new AuthorizePayment(orderId, Guid.NewGuid(), 50m, "USD"), Context, Ct);
        await _db.SaveChangesAsync(Ct);

        var payment = await _db.Payments.SingleAsync(p => p.OrderId == orderId, Ct);
        payment.Status.ShouldBe(PaymentStatus.Authorized);
        _outbox.Published.ShouldBe([new PaymentAuthorized(orderId, payment.Id)]);
    }

    [Fact]
    public async Task Declines_and_records_the_reason()
    {
        var orderId = Guid.NewGuid();

        await _handler.Handle(new AuthorizePayment(orderId, Guid.NewGuid(), 5000m, "USD"), Context, Ct);

        _outbox.Published.ShouldBe([new PaymentDeclined(orderId, "Amount exceeds the card limit")]);
    }

    [Fact]
    public async Task A_repeated_authorization_returns_the_original_outcome_without_charging_again()
    {
        var orderId = Guid.NewGuid();
        var command = new AuthorizePayment(orderId, Guid.NewGuid(), 50m, "USD");
        await _handler.Handle(command, Context, Ct);
        await _db.SaveChangesAsync(Ct);

        await _handler.Handle(command, Context, Ct);
        await _db.SaveChangesAsync(Ct);

        (await _db.Payments.CountAsync(p => p.OrderId == orderId, Ct)).ShouldBe(1);
        _outbox.Published.Count.ShouldBe(2);
        _outbox.Published[1].ShouldBe(_outbox.Published[0]);
    }

    [Fact]
    public async Task Refunds_an_authorized_payment_once()
    {
        var orderId = Guid.NewGuid();
        await _handler.Handle(new AuthorizePayment(orderId, Guid.NewGuid(), 50m, "USD"), Context, Ct);
        await _db.SaveChangesAsync(Ct);
        _outbox.Published.Clear();

        await _handler.Handle(new RefundPayment(orderId), Context, Ct);
        await _db.SaveChangesAsync(Ct);
        await _handler.Handle(new RefundPayment(orderId), Context, Ct);

        var payment = await _db.Payments.SingleAsync(p => p.OrderId == orderId, Ct);
        payment.Status.ShouldBe(PaymentStatus.Refunded);
        _outbox.Published.ShouldBe([new PaymentRefunded(orderId, payment.Id)]);
    }

    [Fact]
    public async Task Refunding_an_order_without_a_payment_does_nothing()
    {
        await _handler.Handle(new RefundPayment(Guid.NewGuid()), Context, Ct);

        _outbox.Published.ShouldBeEmpty();
    }
}
