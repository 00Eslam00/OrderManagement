using BuildingBlocks.Application.Events;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Tracking.Api.Domain;

namespace Tracking.Api.Data;

public sealed class TrackingDbContext(DbContextOptions<TrackingDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public const string Schema = "tracking";

    public DbSet<TrackedOrder> TrackedOrders => Set<TrackedOrder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        var order = modelBuilder.Entity<TrackedOrder>();
        order.ToTable("TrackedOrders");
        order.HasKey(o => o.OrderId);
        order.Property(o => o.OrderId).ValueGeneratedNever();
        order.Property(o => o.Status).HasMaxLength(20);
        order.Property(o => o.StatusReason).HasMaxLength(500);
        order.Property(o => o.TrackingNumber).HasMaxLength(20);
        order.Property(o => o.ShipmentStatus).HasMaxLength(20);
        order.Property(o => o.Version).IsConcurrencyToken();

        order.OwnsMany(o => o.History, entry =>
        {
            entry.ToTable("TrackingHistory");
            entry.WithOwner().HasForeignKey("OrderId");
            entry.Property(e => e.Kind).HasConversion<string>().HasMaxLength(10);
            entry.Property(e => e.Status).HasMaxLength(20);
            entry.HasKey("OrderId", nameof(TrackingEntry.Kind), nameof(TrackingEntry.Status));
        });
        order.Navigation(o => o.History).HasField("_history").UsePropertyAccessMode(PropertyAccessMode.Field);

        modelBuilder.AddMessagingTables();
    }
}

/// <summary>Lets `dotnet ef` build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimeTrackingDbContextFactory : IDesignTimeDbContextFactory<TrackingDbContext>
{
    public TrackingDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<TrackingDbContext>()
            .UseSqlServer("Server=design-time;Database=Tracking", sql => sql.ConfigureServiceDefaults(TrackingDbContext.Schema))
            .Options,
        NullDomainEventDispatcher.Instance);
}
