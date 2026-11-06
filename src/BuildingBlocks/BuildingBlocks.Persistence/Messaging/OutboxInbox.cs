using BuildingBlocks.Contracts;
using Microsoft.EntityFrameworkCore;

namespace BuildingBlocks.Persistence.Messaging;

/// <summary>A message waiting to be delivered, written in the same transaction as the change that produced it.</summary>
public sealed class OutboxMessage
{
    public Guid Id { get; init; }

    /// <summary>Wire name, e.g. <c>inventory.reserve-stock.v1</c>.</summary>
    public string Type { get; init; } = string.Empty;

    public MessageKind Kind { get; init; }

    public string Payload { get; init; } = string.Empty;

    public Guid? CorrelationId { get; init; }

    public Guid? CausationId { get; init; }

    public string? TraceParent { get; init; }

    public DateTimeOffset OccurredAt { get; init; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public int Attempts { get; set; }

    public string? LastError { get; set; }
}

/// <summary>A message this service has already handled. Its id is the de-duplication key.</summary>
public sealed class InboxMessage
{
    public Guid MessageId { get; init; }

    public string Type { get; init; } = string.Empty;

    public DateTimeOffset ProcessedAt { get; init; }
}

public static class MessagingModel
{
    /// <summary>Adds the outbox and inbox tables to a service's model. Call from OnModelCreating.</summary>
    public static ModelBuilder AddMessagingTables(this ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable("OutboxMessages");
            outbox.HasKey(m => m.Id);
            outbox.Property(m => m.Id).ValueGeneratedNever();
            outbox.Property(m => m.Type).HasMaxLength(200);
            outbox.Property(m => m.Kind).HasConversion<string>().HasMaxLength(10);
            outbox.Property(m => m.TraceParent).HasMaxLength(100);
            outbox.Property(m => m.LastError).HasMaxLength(2000);

            // The relay only ever scans pending messages, oldest first.
            outbox.HasIndex(m => m.OccurredAt).HasFilter("[ProcessedAt] IS NULL");
        });

        modelBuilder.Entity<InboxMessage>(inbox =>
        {
            inbox.ToTable("InboxMessages");
            inbox.HasKey(m => m.MessageId);
            inbox.Property(m => m.MessageId).ValueGeneratedNever();
            inbox.Property(m => m.Type).HasMaxLength(200);
        });

        return modelBuilder;
    }
}
