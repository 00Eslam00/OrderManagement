using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Paging;
using Ordering.Application.Orders.Commands;
using Ordering.Application.Orders.Queries;

namespace Ordering.IntegrationTests;

/// <summary>Outer-loop acceptance tests: real HTTP pipeline, real SQL Server.</summary>
public sealed class OrdersApiTests(OrderingApiFactory factory)
{
    private const string Orders = "/api/v1/orders";

    private readonly HttpClient _client = factory.CreateClient();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record PlaceOrderResponse(Guid Id);

    private static object NewOrder(Guid customerId, decimal unitPrice = 49.99m, int quantity = 2, string currency = "USD") => new
    {
        customerId,
        shippingAddress = new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
        lines = new[]
        {
            new PlaceOrderLine(Guid.NewGuid(), "Keyboard", unitPrice, currency, quantity),
            new PlaceOrderLine(Guid.NewGuid(), "Mouse", 10m, currency, 1),
        },
    };

    private async Task<Guid> PlaceOrder(Guid customerId, string? idempotencyKey = null, object? body = null)
    {
        var response = await Post(body ?? NewOrder(customerId), idempotencyKey);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PlaceOrderResponse>(Ct))!.Id;
    }

    private Task<HttpResponseMessage> Post(object body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Orders) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return _client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    [Fact]
    public async Task Placing_an_order_returns_201_with_location_of_a_pending_order()
    {
        var customerId = Guid.NewGuid();

        var response = await Post(NewOrder(customerId));

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await response.Content.ReadFromJsonAsync<PlaceOrderResponse>(Ct))!.Id;
        response.Headers.Location!.ToString().ShouldBe($"{Orders}/{id}");

        var order = await _client.GetFromJsonAsync<OrderDetailsDto>(response.Headers.Location, Ct);
        order!.Id.ShouldBe(id);
        order.CustomerId.ShouldBe(customerId);
        order.Status.ShouldBe("Pending");
        order.TotalAmount.ShouldBe(109.98m);
        order.Currency.ShouldBe("USD");
        order.ShippingAddress.City.ShouldBe("Cairo");
        order.Lines.Count.ShouldBe(2);
        order.Lines.ShouldContain(l => l.ProductName == "Keyboard" && l.Quantity == 2 && l.LineTotal == 99.98m);
    }

    [Fact]
    public async Task Invalid_request_returns_400_validation_problem_with_field_errors()
    {
        var response = await Post(new { customerId = Guid.Empty, shippingAddress = new ShippingAddressDto("", "", "", ""), lines = Array.Empty<object>() });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await Problem(response)).GetProperty("errors");
        errors.TryGetProperty("CustomerId", out _).ShouldBeTrue();
        errors.TryGetProperty("Lines", out _).ShouldBeTrue();
        errors.TryGetProperty("ShippingAddress.City", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Domain_rule_violation_returns_400_with_error_code()
    {
        var body = new
        {
            customerId = Guid.NewGuid(),
            shippingAddress = new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
            lines = new[]
            {
                new PlaceOrderLine(Guid.NewGuid(), "A", 1m, "USD", 1),
                new PlaceOrderLine(Guid.NewGuid(), "B", 1m, "EUR", 1),
            },
        };

        var response = await Post(body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.MixedCurrencies");
    }

    [Fact]
    public async Task Retrying_with_the_same_idempotency_key_returns_the_same_order()
    {
        var customerId = Guid.NewGuid();
        var key = Guid.NewGuid().ToString();
        var body = NewOrder(customerId); // a retry sends byte-for-byte the same request

        var first = await PlaceOrder(customerId, key, body);
        var second = await PlaceOrder(customerId, key, body);

        second.ShouldBe(first);
        var page = await _client.GetFromJsonAsync<PagedResult<OrderSummaryDto>>($"{Orders}?customerId={customerId}", Ct);
        page!.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Reusing_an_idempotency_key_for_a_different_request_returns_409()
    {
        var customerId = Guid.NewGuid();
        var key = Guid.NewGuid().ToString();
        await PlaceOrder(customerId, key);

        var response = await Post(NewOrder(customerId, unitPrice: 1m), key);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Idempotency.KeyReused");
    }

    [Fact]
    public async Task Unknown_order_returns_404_problem()
    {
        var response = await _client.GetAsync($"{Orders}/{Guid.NewGuid()}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.NotFound");
    }

    [Fact]
    public async Task Cancelling_a_pending_order_returns_204_and_records_the_reason()
    {
        var id = await PlaceOrder(Guid.NewGuid());

        var response = await _client.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "changed my mind" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var order = await _client.GetFromJsonAsync<OrderDetailsDto>($"{Orders}/{id}", Ct);
        order!.Status.ShouldBe("Cancelled");
        order.StatusReason.ShouldBe("changed my mind");
    }

    [Fact]
    public async Task Cancelling_twice_returns_409()
    {
        var id = await PlaceOrder(Guid.NewGuid());
        await _client.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "first" }, Ct);

        var response = await _client.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "second" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.InvalidTransition");
    }

    [Fact]
    public async Task Customer_order_list_is_served_from_the_read_model_newest_first_and_paged()
    {
        var customerId = Guid.NewGuid();
        var first = await PlaceOrder(customerId);
        var second = await PlaceOrder(customerId);
        var third = await PlaceOrder(customerId);
        await _client.PostAsJsonAsync($"{Orders}/{first}/cancel", new { reason = "x" }, Ct);
        await PlaceOrder(Guid.NewGuid()); // another customer's order must not appear

        var page1 = await _client.GetFromJsonAsync<PagedResult<OrderSummaryDto>>($"{Orders}?customerId={customerId}&page=1&pageSize=2", Ct);
        var page2 = await _client.GetFromJsonAsync<PagedResult<OrderSummaryDto>>($"{Orders}?customerId={customerId}&page=2&pageSize=2", Ct);

        page1!.TotalCount.ShouldBe(3);
        page1.Items.Select(o => o.Id).ShouldBe([third, second]);
        page2!.Items.ShouldHaveSingleItem().Id.ShouldBe(first);

        // The projection followed the status change made by the cancel command.
        page2.Items[0].Status.ShouldBe("Cancelled");
        page2.Items[0].ItemCount.ShouldBe(3);
        page2.Items[0].TotalAmount.ShouldBe(109.98m);
    }

    [Fact]
    public async Task Invalid_paging_returns_400()
    {
        var response = await _client.GetAsync($"{Orders}?customerId={Guid.NewGuid()}&pageSize=1000", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Health_endpoint_reports_healthy_when_database_is_reachable()
    {
        var response = await _client.GetAsync("/health", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
