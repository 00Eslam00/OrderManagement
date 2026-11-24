using BuildingBlocks.Application.Paging;
using BuildingBlocks.Domain;
using Ordering.Application.Orders.Commands;
using Ordering.Application.Orders.Queries;
using TestSupport;

namespace Ordering.Application.Tests;

public sealed class OrderQueryTests
{
    private readonly StubOrderQueries _queries = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private OrderDetailsDto StoredOrder(Guid customerId)
    {
        var details = new OrderDetailsDto(
            Guid.NewGuid(), customerId, "Pending", null, 10m, "USD",
            new ShippingAddressDto("1 Main St", "Cairo", "11511", "EG"),
            [new OrderLineDto(Guid.NewGuid(), "Widget", 10m, 1, 10m)],
            DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch);
        _queries.Details = details;
        return details;
    }

    [Fact]
    public async Task Customers_see_their_own_order()
    {
        var customerId = Guid.NewGuid();
        var details = StoredOrder(customerId);

        var result = await new GetOrderByIdHandler(_queries, TestCurrentUser.Customer(customerId)).Handle(new GetOrderById(details.Id), Ct);

        result.Value.ShouldBe(details);
    }

    [Fact]
    public async Task Another_customers_order_looks_like_it_does_not_exist()
    {
        var details = StoredOrder(Guid.NewGuid());

        var result = await new GetOrderByIdHandler(_queries, TestCurrentUser.Customer(Guid.NewGuid())).Handle(new GetOrderById(details.Id), Ct);

        result.Error.ShouldBe(Domain.Orders.OrderErrors.NotFound(new Domain.Orders.OrderId(details.Id)));
    }

    [Fact]
    public async Task Staff_see_any_order()
    {
        var details = StoredOrder(Guid.NewGuid());

        (await new GetOrderByIdHandler(_queries, TestCurrentUser.Support()).Handle(new GetOrderById(details.Id), Ct)).Value.ShouldBe(details);
        (await new GetOrderByIdHandler(_queries, TestCurrentUser.Admin()).Handle(new GetOrderById(details.Id), Ct)).Value.ShouldBe(details);
    }

    [Fact]
    public async Task Get_order_by_id_returns_not_found_for_unknown_order()
    {
        var result = await new GetOrderByIdHandler(_queries, TestCurrentUser.Support()).Handle(new GetOrderById(Guid.NewGuid()), Ct);

        result.Error.Type.ShouldBe(ErrorType.NotFound);
    }

    [Fact]
    public async Task Customers_list_their_own_orders_without_naming_themselves()
    {
        var customerId = Guid.NewGuid();
        _queries.Page = new PagedResult<OrderSummaryDto>([], 2, 5, 7);

        var result = await new GetCustomerOrdersHandler(_queries, TestCurrentUser.Customer(customerId))
            .Handle(new GetCustomerOrders(null, 2, 5), Ct);

        result.Value.ShouldBe(_queries.Page);
        _queries.LastPageRequest.ShouldBe((customerId, 2, 5));
    }

    [Fact]
    public async Task Customers_cannot_list_another_customers_orders()
    {
        var result = await new GetCustomerOrdersHandler(_queries, TestCurrentUser.Customer(Guid.NewGuid()))
            .Handle(new GetCustomerOrders(Guid.NewGuid()), Ct);

        result.Error.Type.ShouldBe(ErrorType.Forbidden);
        _queries.LastPageRequest.ShouldBeNull();
    }

    [Fact]
    public async Task Staff_list_any_customers_orders()
    {
        var customerId = Guid.NewGuid();

        await new GetCustomerOrdersHandler(_queries, TestCurrentUser.Support()).Handle(new GetCustomerOrders(customerId), Ct);

        _queries.LastPageRequest!.Value.CustomerId.ShouldBe(customerId);
    }

    [Fact]
    public async Task Staff_must_say_whose_orders_to_list()
    {
        var result = await new GetCustomerOrdersHandler(_queries, TestCurrentUser.Support()).Handle(new GetCustomerOrders(null), Ct);

        result.Error.Type.ShouldBe(ErrorType.Validation);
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
