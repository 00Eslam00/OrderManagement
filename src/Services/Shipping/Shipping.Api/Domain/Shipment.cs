using System.Security.Cryptography;
using BuildingBlocks.Domain;

namespace Shipping.Api.Domain;

public enum ShipmentStatus
{
    Created,
}

public static class ShipmentErrors
{
    public static readonly Error NoItems = Error.Validation("Shipment.NoItems", "A shipment needs at least one item.");

    public static Error NotFound(Guid orderId) => Error.NotFound("Shipment.NotFound", $"Order '{orderId}' has no shipment.");
}

public sealed class DeliveryAddress(string street, string city, string postalCode, string country) : ValueObject
{
    public string Street { get; private set; } = street;

    public string City { get; private set; } = city;

    public string PostalCode { get; private set; } = postalCode;

    public string Country { get; private set; } = country;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Street;
        yield return City;
        yield return PostalCode;
        yield return Country;
    }
}

public sealed class ShipmentItem
{
    public ShipmentItem(Guid productId, string productName, int quantity)
    {
        ProductId = productId;
        ProductName = productName;
        Quantity = quantity;
    }

    // For EF Core materialization.
    private ShipmentItem()
    {
        ProductName = string.Empty;
    }

    public Guid ProductId { get; private set; }

    public string ProductName { get; private set; }

    public int Quantity { get; private set; }
}

/// <summary>
/// A parcel for one order. Phase 3 only creates it (with a tracking number); the courier lifecycle
/// (picked up, in transit, delivered) streams over Kafka in Phase 4.
/// </summary>
public sealed class Shipment : AggregateRoot<Guid>
{
    private readonly List<ShipmentItem> _items = [];

    private Shipment(Guid orderId, Guid customerId, DeliveryAddress address, string trackingNumber, DateTimeOffset now)
        : base(Guid.CreateVersion7())
    {
        OrderId = orderId;
        CustomerId = customerId;
        Address = address;
        TrackingNumber = trackingNumber;
        Status = ShipmentStatus.Created;
        CreatedAt = now;
    }

    // For EF Core materialization.
    private Shipment()
        : base(Guid.Empty)
    {
        Address = null!;
        TrackingNumber = string.Empty;
    }

    public Guid OrderId { get; private set; }

    public Guid CustomerId { get; private set; }

    public DeliveryAddress Address { get; private set; }

    public IReadOnlyList<ShipmentItem> Items => _items.AsReadOnly();

    public string TrackingNumber { get; private set; }

    public ShipmentStatus Status { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static Result<Shipment> Create(
        Guid orderId,
        Guid customerId,
        DeliveryAddress address,
        IReadOnlyCollection<ShipmentItem> items,
        string trackingNumber,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(items);

        if (items.Count == 0)
        {
            return ShipmentErrors.NoItems;
        }

        var shipment = new Shipment(orderId, customerId, address, trackingNumber, now);
        shipment._items.AddRange(items);
        return shipment;
    }
}

public static class TrackingNumbers
{
    // No 0/O or 1/I: tracking numbers get read out over the phone.
    private static readonly char[] Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray();

    /// <summary><c>OMS</c> + yyMMdd + 8 random characters, e.g. <c>OMS261107K7QX3MPA</c>.</summary>
    public static string New(DateTimeOffset now) =>
        $"OMS{now.UtcDateTime:yyMMdd}{new string(RandomNumberGenerator.GetItems<char>(Alphabet, 8))}";
}
