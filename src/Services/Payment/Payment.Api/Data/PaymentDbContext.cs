using BuildingBlocks.Application.Events;
using BuildingBlocks.Persistence;
using BuildingBlocks.Persistence.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Payment.Api.Domain;

namespace Payment.Api.Data;

public sealed class PaymentDbContext(DbContextOptions<PaymentDbContext> options, IDomainEventDispatcher dispatcher)
    : ServiceDbContext(options, dispatcher)
{
    public const string Schema = "payment";

    public DbSet<OrderPayment> Payments => Set<OrderPayment>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        var payment = modelBuilder.Entity<OrderPayment>();
        payment.ToTable("Payments");
        payment.HasKey(p => p.Id);
        payment.Property(p => p.Id).ValueGeneratedNever();

        // One payment per order: a racing duplicate authorization fails here instead of charging twice.
        payment.HasIndex(p => p.OrderId).IsUnique();
        payment.Property(p => p.Amount).HasPrecision(18, 2);
        payment.Property(p => p.Currency).HasMaxLength(3).IsFixedLength();
        payment.Property(p => p.Status).HasConversion<string>().HasMaxLength(20);
        payment.Property(p => p.GatewayReference).HasMaxLength(100);
        payment.Property(p => p.DeclineReason).HasMaxLength(500);
        payment.Property<byte[]>("RowVersion").IsRowVersion();
        payment.Ignore(p => p.DomainEvents);

        modelBuilder.AddMessagingTables();
    }
}

/// <summary>Lets `dotnet ef` build the model without starting the API or reaching a database.</summary>
internal sealed class DesignTimePaymentDbContextFactory : IDesignTimeDbContextFactory<PaymentDbContext>
{
    public PaymentDbContext CreateDbContext(string[] args) => new(
        new DbContextOptionsBuilder<PaymentDbContext>()
            .UseSqlServer("Server=design-time;Database=Payment", sql => sql.ConfigureServiceDefaults(PaymentDbContext.Schema))
            .Options,
        NullDomainEventDispatcher.Instance);
}
