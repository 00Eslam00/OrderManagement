using System.Net;
using System.Net.Http.Json;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;

namespace EndToEnd.Tests;

/// <summary>
/// The acceptance tests: an order placed over HTTP is carried by the saga across four services through RabbitMQ and
/// delivered by the courier stream over Kafka, or fails with every completed step compensated.
/// </summary>
public sealed class OrderWorkflowTests(SystemFixture system)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> StockProduct(int quantity)
    {
        var productId = Guid.NewGuid();
        (await system.Inventory.PostAsJsonAsync("/api/v1/stock", new { productId, initialQuantity = quantity }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        return productId;
    }

    private async Task<Guid> PlaceOrder(params (Guid ProductId, string Name, decimal Price, int Quantity)[] lines)
    {
        var response = await system.Ordering.PostAsJsonAsync("/api/v1/orders", new
        {
            shippingAddress = new { street = "1 Main St", city = "Cairo", postalCode = "11511", country = "EG" },
            lines = lines.Select(l => new { productId = l.ProductId, productName = l.Name, unitPrice = l.Price, currency = "USD", quantity = l.Quantity }),
        }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }

    private static Task<JsonElement> Get(HttpClient client, string url) => client.GetFromJsonAsync<JsonElement>(url, Ct);

    /// <summary>Polls the order until it reaches a final status of the workflow.</summary>
    private async Task<JsonElement> WaitForOrder(Guid orderId, string expectedStatus)
    {
        var deadline = DateTime.UtcNow.AddSeconds(45);
        JsonElement order = default;
        while (DateTime.UtcNow < deadline)
        {
            order = await Get(system.Ordering, $"/api/v1/orders/{orderId}");
            var status = order.GetProperty("status").GetString();
            if (status == expectedStatus)
            {
                return order;
            }

            await Task.Delay(200, Ct);
        }

        throw new TimeoutException($"Order {orderId} is '{order.GetProperty("status")}', expected '{expectedStatus}'.");
    }

    private async Task<JsonElement> WaitForStock(Guid productId, Func<JsonElement, bool> condition, string because)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            var stock = await Get(system.Inventory, $"/api/v1/stock/{productId}");
            if (condition(stock))
            {
                return stock;
            }

            await Task.Delay(200, Ct);
        }

        throw new TimeoutException($"Timed out waiting until {because}.");
    }

    [Fact]
    public async Task An_order_is_reserved_paid_shipped_fulfilled_and_delivered()
    {
        var keyboard = await StockProduct(10);
        var mouse = await StockProduct(10);

        var orderId = await PlaceOrder((keyboard, "Keyboard", 49.99m, 2), (mouse, "Mouse", 10m, 1));

        // Shipped by the saga over RabbitMQ, then Delivered by the courier's shipment-events stream over Kafka.
        var order = await WaitForOrder(orderId, "Delivered");
        order.GetProperty("totalAmount").GetDecimal().ShouldBe(109.98m);

        var payment = await Get(system.Payment, $"/api/v1/payments/{orderId}");
        payment.GetProperty("status").GetString().ShouldBe("Authorized");
        payment.GetProperty("amount").GetDecimal().ShouldBe(109.98m);

        var shipment = await Get(system.Shipping, $"/api/v1/shipments/{orderId}");
        shipment.GetProperty("trackingNumber").GetString()!.ShouldStartWith("OMS");
        shipment.GetProperty("items").GetArrayLength().ShouldBe(2);
        shipment.GetProperty("status").GetString().ShouldBe("Delivered");
        shipment.GetProperty("progress").GetDouble().ShouldBe(1);

        // FulfillStock is the saga's last command: the goods left the warehouse.
        var stock = await WaitForStock(keyboard, s => s.GetProperty("quantityOnHand").GetInt32() == 8, "the keyboards are fulfilled");
        stock.GetProperty("quantityReserved").GetInt32().ShouldBe(0);
    }

    [Fact]
    public async Task The_order_and_its_delivery_are_streamed_to_kafka_in_order()
    {
        var lamp = await StockProduct(5);
        var orderId = await PlaceOrder((lamp, "Lamp", 25m, 1));
        await WaitForOrder(orderId, "Delivered");
        var key = orderId.ToString();

        // order-events: the full lifecycle, in order, because every event for the order shares one partition.
        var orderEvents = system.ReadStream("order-events", key, TimeSpan.FromSeconds(4)).Select(Envelope).ToList();
        orderEvents[0].GetProperty("type").GetString().ShouldBe("ordering.order-placed.v1");
        orderEvents.Skip(1).Select(e => e.GetProperty("payload").GetProperty("status").GetString())
            .ShouldBe(["StockReserved", "Paid", "Shipped", "Delivered"]);

        // shipment-events: the courier journey.
        system.ReadStream("shipment-events", key, TimeSpan.FromSeconds(3))
            .Select(r => Envelope(r).GetProperty("payload").GetProperty("status").GetString())
            .ShouldBe(["Created", "PickedUp", "InTransit", "Delivered"]);

        // shipment-locations: GPS telemetry, moving monotonically from the warehouse to the door.
        var progress = system.ReadStream("shipment-locations", key, TimeSpan.FromSeconds(3))
            .Select(r => Envelope(r).GetProperty("payload").GetProperty("progress").GetDouble())
            .ToList();
        progress[0].ShouldBe(0);
        progress[^1].ShouldBe(1);
        progress.ShouldBe(progress.Order());
    }

    private static JsonElement Envelope(Confluent.Kafka.ConsumeResult<string, byte[]> record) =>
        JsonSerializer.Deserialize<JsonElement>(record.Message.Value);

    [Fact]
    public async Task The_customer_watches_the_order_live_until_delivery()
    {
        var lamp = await StockProduct(5);
        var orderId = await PlaceOrder((lamp, "Lamp", 25m, 1));

        await using var hub = await system.ConnectTracking();
        var statuses = new ConcurrentQueue<string>();
        var progress = new ConcurrentQueue<double>();
        hub.On<JsonElement>("OrderStatusChanged", u => statuses.Enqueue(u.GetProperty("status").GetString()!));
        hub.On<JsonElement>("CourierMoved", u => progress.Enqueue(u.GetProperty("progress").GetDouble()));

        // Tracking learns about the order from Kafka a moment after it is placed: retry until it can be tracked.
        JsonElement snapshot = default;
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                snapshot = await hub.InvokeAsync<JsonElement>("Track", orderId, Ct);
                break;
            }
            catch (HubException)
            {
                await Task.Delay(100, Ct);
            }
        }

        snapshot.ValueKind.ShouldBe(JsonValueKind.Object, "the order became trackable");
        await WaitForOrder(orderId, "Delivered");
        deadline = DateTime.UtcNow.AddSeconds(15);
        while (!statuses.Contains("Delivered") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }

        // Pushed live over SignalR, from the Kafka streams, all the way to the door.
        statuses.ShouldContain("Shipped");
        statuses.ShouldContain("Delivered");
        progress.ShouldNotBeEmpty();
        progress.Max().ShouldBe(1);

        var final = await hub.InvokeAsync<JsonElement>("Track", orderId, Ct);
        final.GetProperty("status").GetString().ShouldBe("Delivered");
        final.GetProperty("shipmentStatus").GetString().ShouldBe("Delivered");
    }

    [Fact]
    public async Task An_order_for_more_than_is_in_stock_fails_without_charging()
    {
        var scarce = await StockProduct(1);

        var orderId = await PlaceOrder((scarce, "Rare Widget", 5m, 5));

        var order = await WaitForOrder(orderId, "Failed");
        order.GetProperty("statusReason").GetString()!.ShouldStartWith("Out of stock");
        (await system.Payment.GetAsync($"/api/v1/payments/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Get(system.Inventory, $"/api/v1/stock/{scarce}")).GetProperty("quantityAvailable").GetInt32().ShouldBe(1);
    }

    [Fact]
    public async Task A_declined_payment_fails_the_order_and_releases_its_stock()
    {
        var tv = await StockProduct(5);

        var orderId = await PlaceOrder((tv, "Television", SystemFixture.CardLimit + 1m, 1));

        var order = await WaitForOrder(orderId, "Failed");
        order.GetProperty("statusReason").GetString().ShouldBe("Payment declined: Amount exceeds the card limit");
        (await Get(system.Payment, $"/api/v1/payments/{orderId}")).GetProperty("status").GetString().ShouldBe("Declined");

        // Compensation: the reservation made in step 1 is released.
        await WaitForStock(tv, s => s.GetProperty("quantityAvailable").GetInt32() == 5 && s.GetProperty("quantityReserved").GetInt32() == 0, "the stock is released");
        (await system.Shipping.GetAsync($"/api/v1/shipments/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task An_order_for_an_unknown_product_fails()
    {
        var orderId = await PlaceOrder((Guid.NewGuid(), "Ghost", 1m, 1));

        var order = await WaitForOrder(orderId, "Failed");
        order.GetProperty("statusReason").GetString()!.ShouldContain("No stock item exists");
    }

    [Fact]
    public async Task Concurrent_orders_for_the_last_units_never_oversell()
    {
        var hot = await StockProduct(3);

        var orders = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => PlaceOrder((hot, "Hot Item", 20m, 1))));
        var finals = await Task.WhenAll(orders.Select(async id =>
        {
            var deadline = DateTime.UtcNow.AddSeconds(60);
            while (DateTime.UtcNow < deadline)
            {
                var status = (await Get(system.Ordering, $"/api/v1/orders/{id}")).GetProperty("status").GetString();
                if (status is "Delivered" or "Failed")
                {
                    return status;
                }

                await Task.Delay(200, Ct);
            }

            return "Stuck";
        }));

        finals.Count(s => s == "Delivered").ShouldBe(3);
        finals.Count(s => s == "Failed").ShouldBe(5);
        await WaitForStock(hot, s => s.GetProperty("quantityOnHand").GetInt32() == 0 && s.GetProperty("quantityReserved").GetInt32() == 0, "all three units shipped");
    }
}
