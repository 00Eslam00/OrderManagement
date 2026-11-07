using BuildingBlocks.Application.Events;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Shipping.Api.Domain;

namespace Shipping.Api.Data;

public sealed class ShippingDbContext(DbContextOptions<ShippingDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public const string Schema = "shipping";

    public DbSet<Shipment> Shipments => Set<Shipment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        var shipment = modelBuilder.Entity<Shipment>();
        shipment.ToTable("Shipments");
        shipment.HasKey(s => s.Id);
        shipment.Property(s => s.Id).ValueGeneratedNever();
        shipment.HasIndex(s => s.OrderId).IsUnique(); // one shipment per order
        shipment.Property(s => s.TrackingNumber).HasMaxLength(20);
        shipment.HasIndex(s => s.TrackingNumber).IsUnique();
        shipment.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
        shipment.HasIndex(s => s.Status); // the courier simulator scans undelivered parcels
        shipment.Property<byte[]>("RowVersion").IsRowVersion();
        shipment.Ignore(s => s.DomainEvents);

        shipment.OwnsOne(s => s.Address, address =>
        {
            address.Property(a => a.Street).HasColumnName("Street").HasMaxLength(200);
            address.Property(a => a.City).HasColumnName("City").HasMaxLength(100);
            address.Property(a => a.PostalCode).HasColumnName("PostalCode").HasMaxLength(20);
            address.Property(a => a.Country).HasColumnName("Country").HasMaxLength(60);
        });
        shipment.Navigation(s => s.Address).IsRequired();

        shipment.OwnsMany(s => s.Items, item =>
        {
            item.ToTable("ShipmentItems");
            item.WithOwner().HasForeignKey("ShipmentId");
            item.HasKey("ShipmentId", nameof(ShipmentItem.ProductId));
            item.Property(i => i.ProductName).HasMaxLength(200);
        });
        shipment.Navigation(s => s.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);

        modelBuilder.AddMessagingTables();
    }
}

/// <summary>Lets `dotnet ef` build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimeShippingDbContextFactory : IDesignTimeDbContextFactory<ShippingDbContext>
{
    public ShippingDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<ShippingDbContext>()
            .UseSqlServer("Server=design-time;Database=Shipping", sql => sql.ConfigureServiceDefaults(ShippingDbContext.Schema))
            .Options,
        NullDomainEventDispatcher.Instance);
}
