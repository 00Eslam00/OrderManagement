using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BuildingBlocks.Application.Paging;
using Catalog.Api.Features.Products;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using TestSupport;

namespace Catalog.IntegrationTests;

public sealed class ProductsApiTests(CatalogApiFactory factory)
{
    private const string Products = "/api/v1/products";

    private readonly HttpClient _client = AsAdmin(factory.CreateClient());

    private static HttpClient AsAdmin(HttpClient client)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Instance.Admin());
        return client;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Created(Guid Id);

    private static string UniqueSku() => $"SKU-{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    private async Task<Guid> Create(string? name = null, string? sku = null, decimal price = 49.99m)
    {
        var response = await _client.PostAsJsonAsync(
            Products,
            new { sku = sku ?? UniqueSku(), name = name ?? "Mechanical Keyboard", description = "Brown switches", price, currency = "usd" },
            Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<Created>(Ct))!.Id;
    }

    private Task<ProductDto?> Get(Guid id) => _client.GetFromJsonAsync<ProductDto>($"{Products}/{id}", Ct);

    private static async Task<string?> Code(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    [Fact]
    public async Task Creating_a_product_returns_201_and_location()
    {
        var sku = UniqueSku().ToLowerInvariant();

        var response = await _client.PostAsJsonAsync(
            Products, new { sku, name = "Mouse", price = 10m, currency = "usd" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Created);
        var product = await _client.GetFromJsonAsync<ProductDto>(response.Headers.Location, Ct);
        product!.Sku.ShouldBe(sku.ToUpperInvariant());
        product.Currency.ShouldBe("USD");
        product.IsActive.ShouldBeTrue();
    }

    [Fact]
    public async Task Anyone_can_browse_the_catalog_without_signing_in()
    {
        var id = await Create(name: "Public Lamp");
        var anonymous = factory.CreateClient();

        (await anonymous.GetAsync($"{Products}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
        (await anonymous.GetAsync($"{Products}?search=Public", Ct)).StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_admins_can_change_the_catalog()
    {
        var id = await Create();
        var anonymous = factory.CreateClient();
        var customer = factory.CreateClient();
        customer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestTokens.Instance.Customer(Guid.NewGuid()));
        var body = new { sku = UniqueSku(), name = "Hack", price = 0m, currency = "USD" };

        (await anonymous.PostAsJsonAsync(Products, body, Ct)).StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await customer.PostAsJsonAsync(Products, body, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await customer.PutAsJsonAsync($"{Products}/{id}", new { name = "Hack", price = 0m, currency = "USD" }, Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await customer.DeleteAsync($"{Products}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await Get(id))!.IsActive.ShouldBeTrue();
    }

    [Fact]
    public async Task Duplicate_sku_returns_409()
    {
        var sku = UniqueSku();
        await Create(sku: sku);

        var response = await _client.PostAsJsonAsync(Products, new { sku, name = "Other", price = 1m, currency = "USD" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await Code(response)).ShouldBe("Product.DuplicateSku");
    }

    [Fact]
    public async Task Invalid_product_returns_400_with_field_errors()
    {
        var response = await _client.PostAsJsonAsync(Products, new { sku = "", name = "", price = -1m, currency = "" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var errors = (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("errors");
        errors.TryGetProperty("Sku", out _).ShouldBeTrue();
        errors.TryGetProperty("Price", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Unknown_product_returns_404()
    {
        var response = await _client.GetAsync($"{Products}/{Guid.NewGuid()}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await Code(response)).ShouldBe("Product.NotFound");
    }

    [Fact]
    public async Task Reads_are_served_from_the_cache()
    {
        var id = await Create(name: "Original");
        (await Get(id))!.Name.ShouldBe("Original"); // populates the cache

        await using (factory.CreateScope(out var db))
        {
            // Change the row behind the API's back: a cached read must not see it.
            await db.Products.Where(p => p.Id == id).ExecuteUpdateAsync(p => p.SetProperty(x => x.Name, "Changed in database"), Ct);
        }

        (await Get(id))!.Name.ShouldBe("Original");
    }

    [Fact]
    public async Task Cached_products_are_stored_in_redis()
    {
        var id = await Create();
        await Get(id);

        var redis = factory.Services.GetRequiredService<IDistributedCache>();
        (await redis.GetAsync(ProductCache.Key(id), Ct)).ShouldNotBeNull();
    }

    [Fact]
    public async Task Updating_a_product_invalidates_its_cache_entry()
    {
        var id = await Create(name: "Before");
        await Get(id); // cached

        var response = await _client.PutAsJsonAsync(
            $"{Products}/{id}", new { name = "After", description = (string?)null, price = 59m, currency = "EUR" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        var product = await Get(id);
        (product!.Name, product.Price, product.Currency).ShouldBe(("After", 59m, "EUR"));
    }

    [Fact]
    public async Task Deactivated_products_stay_readable_but_leave_the_default_listing()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var id = await Create(name: $"Retired {token}");
        await Get(id); // cached

        (await _client.DeleteAsync($"{Products}/{id}", Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        (await Get(id))!.IsActive.ShouldBeFalse();
        var active = await _client.GetFromJsonAsync<PagedResult<ProductDto>>($"{Products}?search={token}", Ct);
        active!.TotalCount.ShouldBe(0);
        var all = await _client.GetFromJsonAsync<PagedResult<ProductDto>>($"{Products}?search={token}&includeInactive=true", Ct);
        all!.Items.ShouldHaveSingleItem().Id.ShouldBe(id);
    }

    [Fact]
    public async Task Listing_searches_by_name_and_pages_in_name_order()
    {
        var token = Guid.NewGuid().ToString("N")[..8];
        var c = await Create(name: $"C {token}");
        var a = await Create(name: $"A {token}");
        var b = await Create(name: $"B {token}");

        var page1 = await _client.GetFromJsonAsync<PagedResult<ProductDto>>($"{Products}?search={token}&page=1&pageSize=2", Ct);
        var page2 = await _client.GetFromJsonAsync<PagedResult<ProductDto>>($"{Products}?search={token}&page=2&pageSize=2", Ct);

        page1!.TotalCount.ShouldBe(3);
        page1.Items.Select(p => p.Id).ShouldBe([a, b]);
        page2!.Items.Select(p => p.Id).ShouldBe([c]);
    }

    [Fact]
    public async Task Updating_an_unknown_product_returns_404()
    {
        var response = await _client.PutAsJsonAsync(
            $"{Products}/{Guid.NewGuid()}", new { name = "X", price = 1m, currency = "USD" }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }
}
