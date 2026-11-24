using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Inventory.Application.Stock;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using TestSupport;

namespace Inventory.IntegrationTests;

public sealed class InventoryApiTests(InventoryApiFactory factory)
{
    private readonly HttpClient _client = As(factory.CreateClient(), TestTokens.Instance.Admin());

    private static HttpClient As(HttpClient client, string token)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<Guid> CreateStock(int quantity)
    {
        var productId = Guid.NewGuid();
        var response = await _client.PostAsJsonAsync("/api/v1/stock", new { productId, initialQuantity = quantity }, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return productId;
    }

    private Task<StockItemDto?> GetStock(Guid productId) =>
        _client.GetFromJsonAsync<StockItemDto>($"/api/v1/stock/{productId}", Ct);

    private Task<HttpResponseMessage> Reserve(Guid orderId, params (Guid ProductId, int Quantity)[] items) =>
        _client.PostAsJsonAsync(
            "/api/v1/reservations",
            new { orderId, items = items.Select(i => new { productId = i.ProductId, quantity = i.Quantity }) },
            Ct);

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    [Fact]
    public async Task Creates_stock_and_returns_its_location()
    {
        var productId = Guid.NewGuid();

        var response = await _client.PostAsJsonAsync("/api/v1/stock", new { productId, initialQuantity = 7 }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        response.Headers.Location!.ToString().ShouldBe($"/api/v1/stock/{productId}");
        var stock = await GetStock(productId);
        (stock!.QuantityOnHand, stock.QuantityReserved, stock.QuantityAvailable).ShouldBe((7, 0, 7));
    }

    [Fact]
    public async Task Inventory_is_an_admin_only_operations_api()
    {
        var productId = await CreateStock(5);
        var anonymous = factory.CreateClient();
        var customer = As(factory.CreateClient(), TestTokens.Instance.Customer(Guid.NewGuid()));
        var support = As(factory.CreateClient(), TestTokens.Instance.Support());

        (await anonymous.GetAsync($"/api/v1/stock/{productId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await customer.GetAsync($"/api/v1/stock/{productId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await support.GetAsync($"/api/v1/stock/{productId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await customer.PostAsJsonAsync("/api/v1/reservations", new { orderId = Guid.NewGuid(), items = new[] { new { productId, quantity = 5 } } }, Ct))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await GetStock(productId))!.QuantityAvailable.ShouldBe(5);
    }

    [Fact]
    public async Task Creating_stock_twice_for_a_product_returns_409()
    {
        var productId = await CreateStock(1);

        var response = await _client.PostAsJsonAsync("/api/v1/stock", new { productId, initialQuantity = 1 }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(response)).ShouldBe("Stock.AlreadyExists");
    }

    [Fact]
    public async Task Restocking_increases_on_hand()
    {
        var productId = await CreateStock(1);

        var response = await _client.PostAsJsonAsync($"/api/v1/stock/{productId}/restock", new { quantity = 4 }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await GetStock(productId))!.QuantityOnHand.ShouldBe(5);
    }

    [Fact]
    public async Task Reserving_holds_stock_with_an_expiry()
    {
        var productId = await CreateStock(10);
        var orderId = Guid.NewGuid();

        var response = await Reserve(orderId, (productId, 3));

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var stock = await GetStock(productId);
        stock!.QuantityAvailable.ShouldBe(7);
        var reservation = stock.Reservations.ShouldHaveSingleItem();
        reservation.OrderId.ShouldBe(orderId);
        reservation.ExpiresAt.ShouldBe(factory.Clock.GetUtcNow().AddMinutes(15));
    }

    [Fact]
    public async Task Repeating_a_reservation_is_idempotent()
    {
        var productId = await CreateStock(10);
        var orderId = Guid.NewGuid();

        (await Reserve(orderId, (productId, 3))).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await Reserve(orderId, (productId, 3))).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetStock(productId))!.QuantityReserved.ShouldBe(3);
    }

    [Fact]
    public async Task A_shortage_on_any_line_reserves_nothing()
    {
        var plenty = await CreateStock(10);
        var scarce = await CreateStock(1);

        var response = await Reserve(Guid.NewGuid(), (plenty, 2), (scarce, 5));

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(response)).ShouldBe("Stock.Insufficient");
        (await GetStock(plenty))!.QuantityReserved.ShouldBe(0);
    }

    [Fact]
    public async Task Reserving_an_unknown_product_returns_404()
    {
        var response = await Reserve(Guid.NewGuid(), (Guid.NewGuid(), 1));

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Code(response)).ShouldBe("Stock.NotFound");
    }

    [Fact]
    public async Task Invalid_reservation_request_returns_400()
    {
        var response = await Reserve(Guid.Empty);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Releasing_restores_availability_and_can_be_repeated()
    {
        var productId = await CreateStock(10);
        var orderId = Guid.NewGuid();
        await Reserve(orderId, (productId, 4));

        (await _client.DeleteAsync($"/api/v1/reservations/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await _client.DeleteAsync($"/api/v1/reservations/{orderId}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await GetStock(productId))!.QuantityAvailable.ShouldBe(10);
    }

    [Fact]
    public async Task Fulfilling_consumes_the_reservation_and_reduces_on_hand()
    {
        var productId = await CreateStock(10);
        var orderId = Guid.NewGuid();
        await Reserve(orderId, (productId, 4));

        var response = await _client.PostAsync($"/api/v1/reservations/{orderId}/fulfill", null, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var stock = await GetStock(productId);
        (stock!.QuantityOnHand, stock.QuantityReserved).ShouldBe((6, 0));
    }

    [Fact]
    public async Task Concurrent_reservations_never_oversell()
    {
        const int unitsInStock = 10;
        const int concurrentOrders = 50;
        var productId = await CreateStock(unitsInStock);

        var responses = await Task.WhenAll(
            Enumerable.Range(0, concurrentOrders).Select(_ => Reserve(Guid.NewGuid(), (productId, 1))));

        responses.Count(r => r.StatusCode == HttpStatusCode.NoContent).ShouldBe(unitsInStock);
        var rejected = responses.Where(r => r.StatusCode != HttpStatusCode.NoContent).ToList();
        rejected.ShouldAllBe(r => r.StatusCode == HttpStatusCode.Conflict);
        (await Task.WhenAll(rejected.Select(Code))).ShouldAllBe(code => code == "Stock.Insufficient");

        var stock = await GetStock(productId);
        (stock!.QuantityReserved, stock.QuantityAvailable, stock.Reservations.Count).ShouldBe((unitsInStock, 0, unitsInStock));
    }

    [Fact]
    public async Task Expired_reservations_are_released()
    {
        var productId = await CreateStock(10);
        await Reserve(Guid.NewGuid(), (productId, 4));
        factory.Clock.Advance(TimeSpan.FromMinutes(15));

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var expired = await scope.ServiceProvider.GetRequiredService<ISender>().Send(new ExpireReservations(), Ct);
            expired.Value.ShouldBeGreaterThanOrEqualTo(1);
        }

        (await GetStock(productId))!.QuantityAvailable.ShouldBe(10);
    }
}
