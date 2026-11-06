using BuildingBlocks.Application.Paging;
using BuildingBlocks.Domain;
using Ordering.Application.Orders.Commands;
using Ordering.Application.Orders.Queries;

namespace Ordering.Application.Tests;

public sealed class OrderQueryTests
{
    private readonly StubOrderQueries _queries = new();

    [Fact]
    public async Task Get_order_by_id_returns_the_details()
    {
        var details = new OrderDetailsDto(
            Guid.NewGuid(), Guid.NewGuid(), "Pending", null, 10m, "USD",
            new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
            [new OrderLineDto(Guid.NewGuid(), "Widget", 10m, 1, 10m)],
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        _queries.Details = details;

        var result = await new GetOrderByIdHandler(_queries).Handle(new GetOrderById(details.Id), TestContext.Current.CancellationToken);

        result.Value.ShouldBe(details);
    }

    [Fact]
    public async Task Get_order_by_id_returns_not_found_for_unknown_order()
    {
        var result = await new GetOrderByIdHandler(_queries).Handle(new GetOrderById(Guid.NewGuid()), TestContext.Current.CancellationToken);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Get_customer_orders_passes_paging_through()
    {
        var customerId = Guid.NewGuid();
        _queries.Page = new PagedResult<OrderSummaryDto>([], 2, 5, 7);

        var result = await new GetCustomerOrdersHandler(_queries)
            .Handle(new GetCustomerOrders(customerId, 2, 5), TestContext.Current.CancellationToken);

        result.Value.ShouldBe(_queries.Page);
        _queries.LastPageRequest.ShouldBe((customerId, 2, 5));
    }

    [Theory]
    [InlineData(0, 20, "Page")]
    [InlineData(1, 0, "PageSize")]
    [InlineData(1, 101, "PageSize")]
    public void Get_customer_orders_validates_paging(int page, int pageSize, string invalidProperty)
    {
        new GetCustomerOrdersValidator().Validate(new GetCustomerOrders(Guid.NewGuid(), page, pageSize))
            .Errors.ShouldContain(e => e.PropertyName == invalidProperty);
    }
}
