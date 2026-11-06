using BuildingBlocks.Application.Events;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Ordering.Application.Abstractions;
using Ordering.Application.Fulfillment;
using Ordering.Domain.Orders;
using Ordering.Infrastructure.ReadModel;

namespace Ordering.Infrastructure.Persistence;

public sealed class OrderingDbContext(DbContextOptions<OrderingDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public const string Schema = "ordering";

    public DbSet<Order> Orders => Set<Order>();

    public DbSet<OrderSummary> OrderSummaries => Set<OrderSummary>();

    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();

    public DbSet<OrderFulfillmentSaga> Fulfillments => Set<OrderFulfillmentSaga>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(OrderingDbContext).Assembly);
        modelBuilder.AddMessagingTables();
    }
}
