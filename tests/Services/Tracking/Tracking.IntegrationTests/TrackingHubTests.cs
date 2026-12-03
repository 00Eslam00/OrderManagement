using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;
using TestSupport;
using Tracking.Api.Hubs;
using OrderStream = Contracts.Ordering;
using ShipmentStream = Contracts.Shipping;

namespace Tracking.IntegrationTests;

public sealed class TrackingHubTests(TrackingFixture fixture)
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.UtcNow;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Everything a client receives on its connection.</summary>
    private sealed class Watcher
    {
        public ConcurrentQueue<OrderStatusUpdate> Statuses { get; } = new();

        public ConcurrentQueue<ShipmentStatusUpdate> Shipments { get; } = new();

        public ConcurrentQueue<CourierPositionUpdate> Positions { get; } = new();

        public static Watcher On(HubConnection connection)
        {
            var watcher = new Watcher();
            connection.On<OrderStatusUpdate>(nameof(ITrackingClient.OrderStatusChanged), watcher.Statuses.Enqueue);
            connection.On<ShipmentStatusUpdate>(nameof(ITrackingClient.ShipmentStatusChanged), watcher.Shipments.Enqueue);
            connection.On<CourierPositionUpdate>(nameof(ITrackingClient.CourierMoved), watcher.Positions.Enqueue);
            return watcher;
        }
    }

    private static async Task<T> Eventually<T>(Func<Task<T?>> probe, string because, int timeoutMs = 30_000)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (await probe() is { } found)
                {
                    return found;
                }
            }
            catch (HubException ex)
            {
                last = ex; // e.g. the order isn't in the projection yet
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Timed out waiting until {because}. Last error: {last?.Message}");
    }

    /// <summary>Starts tracking once the projection knows the order (Kafka delivery is asynchronous).</summary>
    private static Task<TrackingSnapshot> Track(HubConnection connection, Guid orderId) =>
        Eventually(() => connection.InvokeAsync<TrackingSnapshot>(nameof(TrackingHub.Track), orderId, Ct)!, $"order {orderId} can be tracked");

    private async Task<Guid> PlacedOrder(Guid customerId)
    {
        var orderId = Guid.NewGuid();
        await fixture.Publish(new OrderStream.OrderPlaced(orderId, customerId, 25m, "USD", 1, T0), orderId);
        return orderId;
    }

    [Fact]
    public async Task Connecting_requires_a_valid_token()
    {
        await Should.ThrowAsync<HttpRequestException>(() => fixture.A.Connect(token: null));
        await Should.ThrowAsync<HttpRequestException>(() => fixture.A.Connect("not-a-jwt"));
    }

    [Fact]
    public async Task A_customer_follows_their_order_live()
    {
        var customerId = Guid.NewGuid();
        var orderId = await PlacedOrder(customerId);
        await using var connection = await fixture.A.Connect(TestTokens.Instance.Customer(customerId));
        var watcher = Watcher.On(connection);

        var snapshot = await Track(connection, orderId);
        snapshot.Status.ShouldBe("Pending");

        await fixture.Publish(new OrderStream.OrderStatusChanged(orderId, customerId, "StockReserved", null, T0.AddSeconds(1)), orderId);
        await fixture.Publish(new ShipmentStream.ShipmentStatusChanged(orderId, Guid.NewGuid(), "OMS261124ABCD2345", "PickedUp", T0.AddSeconds(2)), orderId);

        // Track() joins the group before reading the snapshot, so a "Pending" push may also arrive: by design.
        var status = await Eventually(() => Task.FromResult(watcher.Statuses.FirstOrDefault(s => s.Status == "StockReserved")), "the status update arrives");
        (status.OrderId, status.Status).ShouldBe((orderId, "StockReserved"));
        var shipment = await Eventually(() => Task.FromResult(watcher.Shipments.FirstOrDefault()), "the shipment update arrives");
        (shipment.Status, shipment.TrackingNumber).ShouldBe(("PickedUp", "OMS261124ABCD2345"));
    }

    [Fact]
    public async Task A_customer_cannot_track_another_customers_order()
    {
        var orderId = await PlacedOrder(Guid.NewGuid());
        await using var owner = await fixture.A.Connect(TestTokens.Instance.Support());
        await Track(owner, orderId); // the projection has it

        await using var stranger = await fixture.A.Connect(TestTokens.Instance.Customer(Guid.NewGuid()));

        var error = await Should.ThrowAsync<HubException>(() => stranger.InvokeAsync<TrackingSnapshot>(nameof(TrackingHub.Track), orderId, Ct));
        error.Message.ShouldContain("not found"); // same answer as for an order that doesn't exist
    }

    [Fact]
    public async Task Courier_positions_are_throttled_but_the_arrival_always_gets_through()
    {
        var customerId = Guid.NewGuid();
        var orderId = await PlacedOrder(customerId);
        await using var connection = await fixture.A.Connect(TestTokens.Instance.Customer(customerId));
        var watcher = Watcher.On(connection);
        await Track(connection, orderId);
        var shipmentId = Guid.NewGuid();

        // A fast burst, well inside the push interval.
        foreach (var (progress, seconds) in new[] { (0.1, 1), (0.2, 2), (0.3, 3), (1.0, 4) })
        {
            await fixture.Publish(new ShipmentStream.CourierLocationUpdated(orderId, shipmentId, 30.05, 31.24, progress, T0.AddSeconds(seconds)), orderId);
        }

        await Eventually(() => Task.FromResult(watcher.Positions.Any(p => p.Progress >= 1) ? "arrived" : null), "the arrival is pushed");
        watcher.Positions.Select(p => p.Progress).ShouldBe([0.1, 1.0]);

        // The projection itself kept every update: a reconnecting client sees the latest position.
        await using var later = await fixture.B.Connect(TestTokens.Instance.Customer(customerId));
        (await Track(later, orderId)).Progress.ShouldBe(1.0);
    }

    [Fact]
    public async Task A_reconnecting_client_gets_the_full_current_state_and_timeline()
    {
        var customerId = Guid.NewGuid();
        var orderId = await PlacedOrder(customerId);
        await fixture.Publish(new OrderStream.OrderStatusChanged(orderId, customerId, "Paid", null, T0.AddSeconds(2)), orderId);
        await fixture.Publish(new OrderStream.OrderStatusChanged(orderId, customerId, "StockReserved", null, T0.AddSeconds(1)), orderId); // late
        await fixture.Publish(new ShipmentStream.ShipmentStatusChanged(orderId, Guid.NewGuid(), "OMS261124WXYZ6789", "Created", T0.AddSeconds(3)), orderId);

        await using var connection = await fixture.A.Connect(TestTokens.Instance.Customer(customerId));
        var snapshot = await Eventually(async () =>
        {
            var s = await connection.InvokeAsync<TrackingSnapshot>(nameof(TrackingHub.Track), orderId, Ct);
            return s.History.Count == 4 ? s : null;
        }, "every event is projected");

        snapshot.Status.ShouldBe("Paid"); // the late StockReserved didn't move it back
        snapshot.TrackingNumber.ShouldBe("OMS261124WXYZ6789");
        snapshot.History.Select(h => h.Status).ShouldBe(["Pending", "StockReserved", "Paid", "Created"]);
    }

    [Fact]
    public async Task Events_that_arrive_before_the_order_is_known_are_not_lost()
    {
        var customerId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        await fixture.Publish(new ShipmentStream.CourierLocationUpdated(orderId, Guid.NewGuid(), 30.06, 31.25, 0.4, T0.AddMinutes(5)), orderId);
        await Task.Delay(500, Ct);
        await fixture.Publish(new OrderStream.OrderPlaced(orderId, customerId, 25m, "USD", 1, T0), orderId);

        await using var connection = await fixture.A.Connect(TestTokens.Instance.Customer(customerId));
        var snapshot = await Eventually(async () =>
        {
            var s = await connection.InvokeAsync<TrackingSnapshot>(nameof(TrackingHub.Track), orderId, Ct);
            return s.Progress is not null ? s : null;
        }, "the earlier position is part of the snapshot");

        (snapshot.Latitude, snapshot.Progress).ShouldBe((30.06, 0.4));
    }

    [Fact]
    public async Task Updates_reach_clients_connected_to_another_instance_through_the_redis_backplane()
    {
        var customerId = Guid.NewGuid();
        var orderId = await PlacedOrder(customerId);
        await using var connection = await fixture.A.Connect(TestTokens.Instance.Customer(customerId));
        var watcher = Watcher.On(connection);
        await Track(connection, orderId);

        // Instance B (not A) sends to the order's group.
        var hubOnB = fixture.B.Services.GetRequiredService<IHubContext<TrackingHub, ITrackingClient>>();
        await hubOnB.Clients.Group(TrackingHub.GroupFor(orderId))
            .OrderStatusChanged(new OrderStatusUpdate(orderId, "Shipped", null, T0.AddMinutes(1)));

        var update = await Eventually(() => Task.FromResult(watcher.Statuses.FirstOrDefault(s => s.Status == "Shipped")), "B's push reaches A's client");
        update.OrderId.ShouldBe(orderId);
    }

    [Fact]
    public async Task The_snapshot_is_also_available_over_http_with_the_same_rules()
    {
        var customerId = Guid.NewGuid();
        var orderId = await PlacedOrder(customerId);
        await using (var connection = await fixture.A.Connect(TestTokens.Instance.Customer(customerId)))
        {
            await Track(connection, orderId);
        }

        HttpClient Client(string token)
        {
            var client = fixture.A.CreateClient();
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            return client;
        }

        var own = await Client(TestTokens.Instance.Customer(customerId)).GetFromJsonAsync<TrackingSnapshot>($"/api/v1/tracking/{orderId}", Ct);
        own!.Status.ShouldBe("Pending");
        (await Client(TestTokens.Instance.Customer(Guid.NewGuid())).GetAsync($"/api/v1/tracking/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
