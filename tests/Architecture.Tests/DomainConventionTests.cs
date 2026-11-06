using System.Reflection;
using BuildingBlocks.Application.Messaging;
using BuildingBlocks.Application.Messaging.Integration;
using BuildingBlocks.Domain;
using MediatR;
using NetArchTest.Rules;

namespace Architecture.Tests;

public sealed class DomainConventionTests
{
    // Catalog, Payment and Shipping are single-project services, so they appear in both lists.
    private static readonly Assembly[] ServiceDomains =
    [
        typeof(Ordering.Domain.Orders.Order).Assembly,
        typeof(Inventory.Domain.Stock.StockItem).Assembly,
        typeof(Catalog.Api.Domain.Product).Assembly,
        typeof(Payment.Api.Domain.OrderPayment).Assembly,
        typeof(Shipping.Api.Domain.Shipment).Assembly,
    ];

    private static readonly Assembly[] ServiceApplications =
    [
        typeof(Ordering.Application.DependencyInjection).Assembly,
        typeof(Inventory.Application.DependencyInjection).Assembly,
        typeof(Catalog.Api.Domain.Product).Assembly,
        typeof(Payment.Api.Domain.OrderPayment).Assembly,
        typeof(Shipping.Api.Domain.Shipment).Assembly,
    ];

    [Fact]
    public void Integration_message_handlers_are_internal_implementation_details()
    {
        var handlers = ServiceApplications
            .SelectMany(a => a.GetTypes())
            .Where(t => t.GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IIntegrationMessageHandler<>)))
            .ToList();

        handlers.Count.ShouldBeGreaterThanOrEqualTo(4, "Ordering, Inventory, Payment and Shipping all handle messages");
        handlers.ShouldAllBe(t => !t.IsPublic && t.IsSealed);
    }

    [Fact]
    public void Message_contracts_depend_only_on_the_message_attribute()
    {
        var result = Types.InAssembly(typeof(Contracts.Inventory.ReserveStock).Assembly)
            .ShouldNot().HaveDependencyOnAny("BuildingBlocks.Domain", "BuildingBlocks.Application", "Microsoft", "MediatR", "Ordering", "Inventory", "Payment", "Shipping", "Catalog")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue($"Contracts must stay a dependency-free shared package: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Domain_layers_never_reference_message_contracts()
    {
        var result = Types.InAssemblies([typeof(Ordering.Domain.Orders.Order).Assembly, typeof(Inventory.Domain.Stock.StockItem).Assembly])
            .ShouldNot().HaveDependencyOnAny("Contracts", "BuildingBlocks.Contracts")
            .GetResult();

        result.IsSuccessful.ShouldBeTrue();
    }

    [Fact]
    public void Domain_building_blocks_are_abstract_so_services_must_derive_their_own_types()
    {
        Types.InAssembly(typeof(Entity<>).Assembly)
            .That().HaveNameStartingWith("Entity").Or().HaveNameStartingWith("AggregateRoot")
            .Or().HaveName(nameof(ValueObject)).Or().HaveName(nameof(DomainEvent))
            .Should().BeAbstract()
            .GetResult().IsSuccessful.ShouldBeTrue();
    }

    [Fact]
    public void Domain_events_value_objects_and_aggregates_are_sealed()
    {
        var selection = Types.InAssemblies(ServiceDomains)
            .That().Inherit(typeof(DomainEvent)).Or().Inherit(typeof(ValueObject)).Or().ImplementInterface(typeof(IAggregateRoot));
        selection.GetTypes().Count().ShouldBeGreaterThan(0, "the rule must select something, or it passes vacuously");

        var result = selection.Should().BeSealed().GetResult();

        result.IsSuccessful.ShouldBeTrue($"Not sealed: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Handlers_and_validators_are_internal_implementation_details()
    {
        var selection = Types.InAssemblies(ServiceApplications)
            .That().ImplementInterface(typeof(IRequestHandler<,>)).Or().ImplementInterface(typeof(IRequestHandler<>))
            .Or().Inherit(typeof(FluentValidation.AbstractValidator<>));
        selection.GetTypes().Count().ShouldBeGreaterThan(0, "the rule must select something, or it passes vacuously");

        var result = selection.Should().NotBePublic().And().BeSealed().GetResult();

        result.IsSuccessful.ShouldBeTrue($"Public or unsealed: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void Every_command_and_query_has_exactly_one_handler()
    {
        var types = ServiceApplications.SelectMany(a => a.GetTypes()).ToList();
        var requests = types.Where(t => t is { IsAbstract: false, IsInterface: false }
            && t.GetInterfaces().Any(i => i == typeof(IBaseCommand) || (i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IQuery<>))));

        foreach (var request in requests)
        {
            var handlers = types.Count(t => t.GetInterfaces().Any(i =>
                i.IsGenericType
                && i.GetGenericTypeDefinition() == typeof(IRequestHandler<,>)
                && i.GetGenericArguments()[0] == request));

            handlers.ShouldBe(1, $"{request.Name} should have exactly one handler");
        }
    }

    [Fact]
    public void The_dependency_rule_actually_detects_a_violation()
    {
        // Guards against a silently-passing rule: Application *does* depend on MediatR,
        // so asserting it doesn't must fail.
        var result = Types.InAssembly(typeof(ICommand).Assembly)
            .ShouldNot().HaveDependencyOn("MediatR")
            .GetResult();

        result.IsSuccessful.ShouldBeFalse();
    }
}
