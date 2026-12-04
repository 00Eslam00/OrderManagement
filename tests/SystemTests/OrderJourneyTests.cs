using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace SystemTests;

/// <summary>
/// What a customer and the back office see of the order workflow, through the deployed gateway: every hop (Identity,
/// YARP, RabbitMQ saga, Kafka streams, SignalR) is the real one.
/// </summary>
public sealed class OrderJourneyTests(SystemUnderTest system)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_customer_order_is_reserved_paid_shipped_and_delivered()
    {
        SystemUnderTest.Require();
        var lamp = await system.StockProduct(10, price: 25m);

        var orderId = await system.Alice.PlaceOrder(lines: (lamp, 2));

        var order = await system.Alice.WaitForOrder(orderId, "Delivered");
        order.GetProperty("totalAmount").GetDecimal().ShouldBe(50m);

        var payment = await system.Admin.Get($"/api/v1/payments/{orderId}");
        payment.GetProperty("status").GetString().ShouldBe("Authorized");
        payment.GetProperty("amount").GetDecimal().ShouldBe(50m);

        var shipment = await system.Alice.Get($"/api/v1/shipments/{orderId}");
        shipment.GetProperty("status").GetString().ShouldBe("Delivered");

        // The saga's last step takes the goods out of the warehouse.
        await OmsClient.Eventually(
            async () => (await system.Admin.Get($"/api/v1/stock/{lamp.Id}")).GetProperty("quantityOnHand").GetInt32() == 8,
            "the stock is fulfilled");
    }

    [Fact]
    public async Task An_order_for_more_than_is_in_stock_fails_without_charging()
    {
        SystemUnderTest.Require();
        var scarce = await system.StockProduct(1);

        var orderId = await system.Alice.PlaceOrder(lines: (scarce, 3));

        var order = await system.Alice.WaitForOrder(orderId, "Failed");
        order.GetProperty("statusReason").GetString()!.ShouldStartWith("Out of stock");
        (await system.Admin.Send(HttpMethod.Get, $"/api/v1/payments/{orderId}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task A_declined_payment_fails_the_order_and_puts_the_stock_back()
    {
        SystemUnderTest.Require();
        var tv = await system.StockProduct(5, price: SystemUnderTest.DeclineAbove + 1, name: "Television");

        var orderId = await system.Bob.PlaceOrder(lines: (tv, 1));

        var order = await system.Bob.WaitForOrder(orderId, "Failed");
        order.GetProperty("statusReason").GetString()!.ShouldStartWith("Payment declined");
        (await system.Admin.Get($"/api/v1/payments/{orderId}")).GetProperty("status").GetString().ShouldBe("Declined");
        await OmsClient.Eventually(
            async () =>
            {
                var stock = await system.Admin.Get($"/api/v1/stock/{tv.Id}");
                return stock.GetProperty("quantityAvailable").GetInt32() == 5 && stock.GetProperty("quantityReserved").GetInt32() == 0;
            },
            "the compensation releases the reservation");
    }

    [Fact]
    public async Task Retrying_a_placement_with_the_same_idempotency_key_creates_one_order()
    {
        SystemUnderTest.Require();
        var lamp = await system.StockProduct(10);
        var key = Guid.NewGuid().ToString();

        var first = await system.Alice.PlaceOrder(key, (lamp, 1));
        var retried = await system.Alice.PlaceOrder(key, (lamp, 1));

        retried.ShouldBe(first);
        await system.Alice.WaitForOrder(first, "Delivered");
        await OmsClient.Eventually(
            async () => (await system.Admin.Get($"/api/v1/stock/{lamp.Id}")).GetProperty("quantityOnHand").GetInt32() == 9,
            "exactly one unit left the warehouse");
    }

    [Fact]
    public async Task The_customer_follows_the_order_live_over_one_websocket()
    {
        SystemUnderTest.Require();
        var lamp = await system.StockProduct(5);
        var orderId = await system.Bob.PlaceOrder(lines: (lamp, 1));

        await using var hub = await system.Bob.ConnectTracking();
        var statuses = new ConcurrentQueue<string>();
        var progress = new ConcurrentQueue<double>();
        hub.On<JsonElement>("OrderStatusChanged", u => statuses.Enqueue(u.GetProperty("status").GetString()!));
        hub.On<JsonElement>("CourierMoved", u => progress.Enqueue(u.GetProperty("progress").GetDouble()));

        // Tracking learns about the order from Kafka a moment after it is placed.
        await OmsClient.Eventually(
            async () =>
            {
                try
                {
                    await hub.InvokeAsync<JsonElement>("Track", orderId, Ct);
                    return true;
                }
                catch (HubException)
                {
                    return false;
                }
            },
            "the order can be tracked",
            timeoutSeconds: 30);

        await OmsClient.Eventually(() => Task.FromResult(statuses.Contains("Delivered")), "the delivery is pushed", timeoutSeconds: 90);
        progress.ShouldNotBeEmpty("the courier's position was pushed along the way");
        progress.Max().ShouldBe(1);
    }
}

/// <summary>The security model as an outsider meets it: the gateway in front, every service enforcing its own rules.</summary>
public sealed class AccessTests(SystemUnderTest system)
{
    [Fact]
    public async Task Browsing_the_catalog_needs_no_account()
    {
        SystemUnderTest.Require();

        (await system.Anonymous.Send(HttpMethod.Get, "/api/v1/products?search=lamp")).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Placing_an_order_needs_a_valid_token()
    {
        SystemUnderTest.Require();

        (await system.Anonymous.Send(HttpMethod.Post, "/api/v1/orders", OmsClient.Order())).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var forged = new OmsClient(SystemUnderTest.BaseAddress!, "eyJhbGciOiJSUzI1NiJ9.eyJzdWIiOiJ4In0.c2lnbmF0dXJl");
        (await forged.Send(HttpMethod.Get, "/api/v1/orders")).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Customers_cannot_manage_stock()
    {
        SystemUnderTest.Require();

        var response = await system.Alice.Send(HttpMethod.Post, "/api/v1/stock", new { productId = Guid.NewGuid(), initialQuantity = 1000 });

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task A_customer_cannot_see_someone_elses_order()
    {
        SystemUnderTest.Require();
        var lamp = await system.StockProduct(5);
        var alicesOrder = await system.Alice.PlaceOrder(lines: (lamp, 1));

        // Not found rather than forbidden: an order id reveals nothing about whether it exists.
        (await system.Bob.Send(HttpMethod.Get, $"/api/v1/orders/{alicesOrder}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await system.Admin.Send(HttpMethod.Get, $"/api/v1/orders/{alicesOrder}")).StatusCode.ShouldBe(HttpStatusCode.OK, "staff can");
    }

    [Fact]
    public async Task Every_response_carries_a_correlation_id()
    {
        SystemUnderTest.Require();

        var response = await system.Anonymous.Send(HttpMethod.Get, "/api/v1/products");

        response.Headers.GetValues("X-Correlation-Id").Single().ShouldNotBeNullOrWhiteSpace();
    }
}
