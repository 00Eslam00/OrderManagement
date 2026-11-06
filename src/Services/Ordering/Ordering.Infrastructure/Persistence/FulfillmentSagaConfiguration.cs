using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Ordering.Application.Fulfillment;

namespace Ordering.Infrastructure.Persistence;

internal sealed class FulfillmentSagaConfiguration : IEntityTypeConfiguration<OrderFulfillmentSaga>
{
    public void Configure(EntityTypeBuilder<OrderFulfillmentSaga> builder)
    {
        builder.ToTable("OrderFulfillments");
        builder.HasKey(s => s.OrderId);
        builder.Property(s => s.OrderId).ValueGeneratedNever();
        builder.Property(s => s.State).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.StepTimeout).HasConversion<long>();
        builder.Property(s => s.TrackingNumber).HasMaxLength(50);
        builder.Property(s => s.FailureReason).HasMaxLength(500);
        builder.Property(s => s.Version).IsConcurrencyToken();
        builder.Ignore(s => s.IsFinished);

        // The timeout worker only scans running sagas by deadline.
        builder.HasIndex(s => s.DeadlineAt).HasFilter("[DeadlineAt] IS NOT NULL");
    }
}
