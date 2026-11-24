using BuildingBlocks.Domain;
using BuildingBlocks.Persistence;
using Microsoft.EntityFrameworkCore;
using Payment.Api.Data;
using Payment.Api.Domain;
using Payment.Api.Features;
using TestSupport;

namespace Payment.Tests;

public sealed class GetPaymentTests : IDisposable
{
    private readonly PaymentDbContext _db = new(
        new DbContextOptionsBuilder<PaymentDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
        NullDomainEventDispatcher.Instance);

    public void Dispose() => _db.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<OrderPayment> Stored(Guid customerId)
    {
        var payment = OrderPayment.Authorized(Guid.NewGuid(), customerId, 20m, "USD", "SIM-1", DateTimeOffset.UnixEpoch);
        _db.Payments.Add(payment);
        await _db.SaveChangesAsync(Ct);
        return payment;
    }

    [Fact]
    public async Task Customers_see_the_payment_for_their_own_order()
    {
        var customerId = Guid.NewGuid();
        var payment = await Stored(customerId);

        var result = await new GetPaymentHandler(_db, TestCurrentUser.Customer(customerId)).Handle(new GetPayment(payment.OrderId), Ct);

        result.Value.Status.ShouldBe("Authorized");
    }

    [Fact]
    public async Task Another_customers_payment_looks_missing()
    {
        var payment = await Stored(Guid.NewGuid());

        var result = await new GetPaymentHandler(_db, TestCurrentUser.Customer(Guid.NewGuid())).Handle(new GetPayment(payment.OrderId), Ct);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Staff_see_any_payment()
    {
        var payment = await Stored(Guid.NewGuid());

        (await new GetPaymentHandler(_db, TestCurrentUser.Support()).Handle(new GetPayment(payment.OrderId), Ct)).IsSuccess.ShouldBeTrue();
    }
}
