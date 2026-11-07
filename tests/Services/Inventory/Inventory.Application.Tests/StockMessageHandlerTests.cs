using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Domain;
using Inventory.Application.Messaging;
using MediatR;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using App = Inventory.Application.Stock;
using Messages = Contracts.Inventory;

namespace Inventory.Application.Tests;

internal sealed class RecordingOutbox : IMessageOutbox
{
    public List<object> Published { get; } = [];

    public void Publish<TEvent>(TEvent message, Guid? correlationId = null)
        where TEvent : class => Published.Add(message);

    public void Send<TCommand>(TCommand message, Guid? correlationId = null)
        where TCommand : class => throw new InvalidOperationException("Inventory only replies with events.");

    public void Stream<TEvent>(TEvent message, string partitionKey, Guid? correlationId = null)
        where TEvent : class => throw new InvalidOperationException("Not used by this service.");
}

public sealed class StockMessageHandlerTests
{
    private readonly ISender _sender = Substitute.For<ISender>();
    private readonly RecordingOutbox _outbox = new();
    private readonly StockMessageHandler _handler;

    public StockMessageHandlerTests() => _handler = new StockMessageHandler(_sender, _outbox, NullLogger<StockMessageHandler>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MessageContext Context => new(Guid.NewGuid(), null, null);

    [Fact]
    public async Task Reserve_command_runs_the_reservation_and_reports_success()
    {
        var orderId = Guid.NewGuid();
        var productId = Guid.NewGuid();
        _sender.Send(Arg.Any<App.ReserveStock>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        await _handler.Handle(new Messages.ReserveStock(orderId, [new Messages.StockLine(productId, 3)]), Context, Ct);

        await _sender.Received(1).Send(
            Arg.Is<App.ReserveStock>(c => c.OrderId == orderId && c.Items.Single() == new App.ReserveStockLine(productId, 3)),
            Arg.Any<CancellationToken>());
        _outbox.Published.ShouldBe([new Messages.StockReserved(orderId)]);
    }

    [Fact]
    public async Task A_failed_reservation_is_reported_with_its_reason()
    {
        var orderId = Guid.NewGuid();
        _sender.Send(Arg.Any<App.ReserveStock>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Error.Conflict("Stock.Insufficient", "only 1 left")));

        await _handler.Handle(new Messages.ReserveStock(orderId, [new Messages.StockLine(Guid.NewGuid(), 3)]), Context, Ct);

        _outbox.Published.ShouldBe([new Messages.StockReservationFailed(orderId, "Stock.Insufficient", "only 1 left")]);
    }

    [Fact]
    public async Task Release_command_releases_without_replying()
    {
        var orderId = Guid.NewGuid();
        _sender.Send(Arg.Any<App.ReleaseStock>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        await _handler.Handle(new Messages.ReleaseStock(orderId), Context, Ct);

        await _sender.Received(1).Send(new App.ReleaseStock(orderId), Arg.Any<CancellationToken>());
        _outbox.Published.ShouldBeEmpty();
    }

    [Fact]
    public async Task Fulfill_command_fulfills_and_tolerates_missing_reservations()
    {
        var orderId = Guid.NewGuid();
        _sender.Send(Arg.Any<App.FulfillStock>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(Error.NotFound("Reservation.NotFound", "none")));

        await _handler.Handle(new Messages.FulfillStock(orderId), Context, Ct);

        await _sender.Received(1).Send(new App.FulfillStock(orderId), Arg.Any<CancellationToken>());
        _outbox.Published.ShouldBeEmpty();
    }
}
