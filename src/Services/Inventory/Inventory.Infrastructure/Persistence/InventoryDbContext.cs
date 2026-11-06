using BuildingBlocks.Application.Events;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Inventory.Domain.Stock;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Inventory.Infrastructure.Persistence;

public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public const string Schema = "inventory";

    public DbSet<StockItem> StockItems => Set<StockItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(InventoryDbContext).Assembly);
        modelBuilder.AddMessagingTables();
    }
}

internal sealed class StockItemConfiguration : IEntityTypeConfiguration<StockItem>
{
    public void Configure(EntityTypeBuilder<StockItem> builder)
    {
        builder.ToTable("StockItems");
        builder.HasKey(s => s.Id);
        builder.Property(s => s.Id).HasColumnName("ProductId").HasConversion(id => id.Value, v => new ProductId(v)).ValueGeneratedNever();

        // The aggregate bumps Version on every change, including reservation-only changes, so the parent row is
        // always updated and checked: two racing reservations can't both commit against the same stock.
        builder.Property(s => s.Version).IsConcurrencyToken();

        builder.OwnsMany(s => s.Reservations, reservation =>
        {
            reservation.ToTable("StockReservations");
            reservation.WithOwner().HasForeignKey("ProductId");
            reservation.Property(r => r.OrderId).HasConversion(id => id.Value, v => new OrderId(v));
            reservation.HasKey("ProductId", nameof(StockReservation.OrderId));
            reservation.HasIndex(r => r.OrderId);
            reservation.HasIndex(r => r.ExpiresAt);
        });
        builder.Navigation(s => s.Reservations).HasField("_reservations").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(s => s.QuantityReserved);
        builder.Ignore(s => s.QuantityAvailable);
        builder.Ignore(s => s.DomainEvents);
    }
}
