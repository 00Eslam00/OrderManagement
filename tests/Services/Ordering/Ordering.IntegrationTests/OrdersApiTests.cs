using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Paging;
using Ordering.Application.Orders.Commands;
using Ordering.Application.Orders.Queries;
using TestSupport;

namespace Ordering.IntegrationTests;

/// <summary>Outer-loop acceptance tests: real HTTP pipeline, real JWT validation, real SQL Server.</summary>
public sealed class OrdersApiTests(OrderingApiFactory factory)
{
    private const string Orders = "/api/v1/orders";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record PlaceOrderResponse(Guid Id);

    /// <summary>A client acting as the holder of <paramref name="token"/>.</summary>
    private HttpClient As(string token)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private HttpClient Customer(Guid customerId) => As(TestTokens.Instance.Customer(customerId));

    private static object NewOrder(decimal unitPrice = 49.99m, int quantity = 2, string currency = "USD") => new
    {
        shippingAddress = new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
        lines = new[]
        {
            new PlaceOrderLine(Guid.NewGuid(), "Keyboard", unitPrice, currency, quantity),
            new PlaceOrderLine(Guid.NewGuid(), "Mouse", 10m, currency, 1),
        },
    };

    private static async Task<Guid> PlaceOrder(HttpClient client, string? idempotencyKey = null, object? body = null)
    {
        var response = await Post(client, body ?? NewOrder(), idempotencyKey);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<PlaceOrderResponse>(Ct))!.Id;
    }

    private static Task<HttpResponseMessage> Post(HttpClient client, object body, string? idempotencyKey = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Orders) { Content = JsonContent.Create(body) };
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return client.SendAsync(request, Ct);
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    [Fact]
    public async Task Placing_an_order_returns_201_with_location_of_a_pending_order_owned_by_the_caller()
    {
        var customerId = Guid.NewGuid();
        var client = Customer(customerId);

        var response = await Post(client, NewOrder());

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var id = (await response.Content.ReadFromJsonAsync<PlaceOrderResponse>(Ct))!.Id;
        response.Headers.Location!.ToString().ShouldBe($"{Orders}/{id}");

        var order = await client.GetFromJsonAsync<OrderDetailsDto>(response.Headers.Location, Ct);
        order!.Id.ShouldBe(id);
        order.CustomerId.ShouldBe(customerId); // from the token, not the request
        order.Status.ShouldBe("Pending");
        order.TotalAmount.ShouldBe(109.98m);
        order.Currency.ShouldBe("USD");
        order.ShippingAddress.City.ShouldBe("Cairo");
        order.Lines.Count.ShouldBe(2);
        order.Lines.ShouldContain(l => l.ProductName == "Keyboard" && l.Quantity == 2 && l.LineTotal == 99.98m);
    }

    [Fact]
    public async Task Requests_without_a_valid_token_are_rejected()
    {
        var anonymous = factory.CreateClient();

        (await anonymous.PostAsJsonAsync(Orders, NewOrder(), Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await anonymous.GetAsync($"{Orders}/{Guid.NewGuid()}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await As("forged.token.value").GetAsync(Orders, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task A_customer_cannot_see_or_cancel_another_customers_order()
    {
        var id = await PlaceOrder(Customer(Guid.NewGuid()));
        var stranger = Customer(Guid.NewGuid());

        var read = await stranger.GetAsync($"{Orders}/{id}", Ct);
        var cancel = await stranger.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "mischief" }, Ct);

        // 404, not 403: a stranger can't even learn that the order exists.
        read.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        cancel.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Support_staff_can_see_any_customers_order_and_list()
    {
        var customerId = Guid.NewGuid();
        var id = await PlaceOrder(Customer(customerId));
        var support = As(TestTokens.Instance.Support());

        (await support.GetAsync($"{Orders}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        var page = await support.GetFromJsonAsync<PagedResult<OrderSummaryDto>>($"{Orders}?customerId={customerId}", Ct);
        page!.Items.ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Fact]
    public async Task A_customer_cannot_list_another_customers_orders()
    {
        var response = await Customer(Guid.NewGuid()).GetAsync($"{Orders}?customerId={Guid.NewGuid()}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.Forbidden");
    }

    [Fact]
    public async Task Invalid_request_returns_400_validation_problem_with_field_errors()
    {
        var response = await Post(Customer(Guid.NewGuid()), new { shippingAddress = new ShippingAddressDto("", "", "", ""), lines = Array.Empty<object>() });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await Problem(response)).GetProperty("errors");
        errors.TryGetProperty("Lines", out _).ShouldBeTrue();
        errors.TryGetProperty("ShippingAddress.City", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Domain_rule_violation_returns_400_with_error_code()
    {
        var body = new
        {
            shippingAddress = new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
            lines = new[]
            {
                new PlaceOrderLine(Guid.NewGuid(), "A", 1m, "USD", 1),
                new PlaceOrderLine(Guid.NewGuid(), "B", 1m, "EUR", 1),
            },
        };

        var response = await Post(Customer(Guid.NewGuid()), body);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.MixedCurrencies");
    }

    [Fact]
    public async Task Retrying_with_the_same_idempotency_key_returns_the_same_order()
    {
        var client = Customer(Guid.NewGuid());
        var key = Guid.NewGuid().ToString();
        var body = NewOrder(); // a retry sends byte-for-byte the same request

        var first = await PlaceOrder(client, key, body);
        var second = await PlaceOrder(client, key, body);

        second.ShouldBe(first);
        var page = await client.GetFromJsonAsync<PagedResult<OrderSummaryDto>>(Orders, Ct);
        page!.TotalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Reusing_an_idempotency_key_for_a_different_request_returns_409()
    {
        var client = Customer(Guid.NewGuid());
        var key = Guid.NewGuid().ToString();
        await PlaceOrder(client, key);

        var response = await Post(client, NewOrder(unitPrice: 1m), key);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Idempotency.KeyReused");
    }

    [Fact]
    public async Task Unknown_order_returns_404_problem()
    {
        var response = await Customer(Guid.NewGuid()).GetAsync($"{Orders}/{Guid.NewGuid()}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.NotFound");
    }

    [Fact]
    public async Task Cancelling_a_pending_order_returns_204_and_records_the_reason()
    {
        var client = Customer(Guid.NewGuid());
        var id = await PlaceOrder(client);

        var response = await client.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "changed my mind" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var order = await client.GetFromJsonAsync<OrderDetailsDto>($"{Orders}/{id}", Ct);
        order!.Status.ShouldBe("Cancelled");
        order.StatusReason.ShouldBe("changed my mind");
    }

    [Fact]
    public async Task Cancelling_twice_returns_409()
    {
        var client = Customer(Guid.NewGuid());
        var id = await PlaceOrder(client);
        await client.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "first" }, Ct);

        var response = await client.PostAsJsonAsync($"{Orders}/{id}/cancel", new { reason = "second" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Problem(response)).GetProperty("code").GetString().ShouldBe("Order.InvalidTransition");
    }

    [Fact]
    public async Task A_customers_order_list_is_served_from_the_read_model_newest_first_and_paged()
    {
        var client = Customer(Guid.NewGuid());
        var first = await PlaceOrder(client);
        var second = await PlaceOrder(client);
        var third = await PlaceOrder(client);
        await client.PostAsJsonAsync($"{Orders}/{first}/cancel", new { reason = "x" }, Ct);
        await PlaceOrder(Customer(Guid.NewGuid())); // another customer's order must not appear

        var page1 = await client.GetFromJsonAsync<PagedResult<OrderSummaryDto>>($"{Orders}?page=1&pageSize=2", Ct);
        var page2 = await client.GetFromJsonAsync<PagedResult<OrderSummaryDto>>($"{Orders}?page=2&pageSize=2", Ct);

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
        var response = await Customer(Guid.NewGuid()).GetAsync($"{Orders}?pageSize=1000", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Health_endpoint_is_anonymous_and_reports_healthy()
    {
        var response = await factory.CreateClient().GetAsync("/health", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
