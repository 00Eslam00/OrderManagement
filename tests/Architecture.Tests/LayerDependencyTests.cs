using System.Reflection;
using NetArchTest.Rules;

namespace Architecture.Tests;

/// <summary>
/// Enforces the Clean Architecture dependency rule: Domain → nothing, Application → Domain only.
/// Each service adds one row to <see cref="Layers"/> when it is created.
/// </summary>
public sealed class LayerDependencyTests
{
    public sealed record ServiceLayers(string Name, Assembly Domain, Assembly Application)
    {
        public override string ToString() => Name;
    }

    public static TheoryData<ServiceLayers> Layers => new()
    {
        new ServiceLayers(
            "BuildingBlocks",
            typeof(BuildingBlocks.Domain.Entity<>).Assembly,
            typeof(BuildingBlocks.Application.Messaging.ICommand).Assembly),
        new ServiceLayers(
            "Ordering",
            typeof(Ordering.Domain.Orders.Order).Assembly,
            typeof(Ordering.Application.DependencyInjection).Assembly),
        new ServiceLayers(
            "Inventory",
            typeof(Inventory.Domain.Stock.StockItem).Assembly,
            typeof(Inventory.Application.DependencyInjection).Assembly),
    };

    private static readonly string[] InfrastructureNamespaces =
    [
        "BuildingBlocks.Persistence",
        "BuildingBlocks.Web",
        "BuildingBlocks.Messaging",
        "BuildingBlocks.Streaming",
        "Microsoft.EntityFrameworkCore",
        "Microsoft.Data.SqlClient",
        "Microsoft.AspNetCore",
        "RabbitMQ",
        "Confluent.Kafka",
        "StackExchange.Redis",
    ];

    [Theory]
    [MemberData(nameof(Layers))]
    public void Domain_has_no_dependency_on_outer_layers_or_frameworks(ServiceLayers layers)
    {
        string[] forbidden =
        [
            "BuildingBlocks.Application",
            "MediatR",
            "FluentValidation",
            "Microsoft.Extensions",
            .. InfrastructureNamespaces,
            .. ServiceLayerNamespaces(layers, "Application", "Infrastructure", "Api"),
        ];

        AssertNoDependencies(layers.Domain, forbidden);
    }

    [Theory]
    [MemberData(nameof(Layers))]
    public void Application_has_no_dependency_on_infrastructure_or_api(ServiceLayers layers)
    {
        string[] forbidden =
        [
            .. InfrastructureNamespaces,
            .. ServiceLayerNamespaces(layers, "Infrastructure", "Api"),
        ];

        AssertNoDependencies(layers.Application, forbidden);
    }

    private static IEnumerable<string> ServiceLayerNamespaces(ServiceLayers layers, params string[] layerNames) =>
        layerNames.Select(layer => $"{layers.Name}.{layer}");

    private static void AssertNoDependencies(Assembly assembly, string[] forbidden)
    {
        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(
            $"{assembly.GetName().Name} has forbidden dependencies: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
}
