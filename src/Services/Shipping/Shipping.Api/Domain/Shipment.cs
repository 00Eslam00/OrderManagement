using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Domain;
using Shipping.Api.Domain.Events;

namespace Shipping.Api.Domain;

public enum ShipmentStatus
{
    Created,
    PickedUp,
    InTransit,
    Delivered,
}

public static class ShipmentErrors
{
    public static readonly Error NoItems = Error.Validation("Shipment.NoItems", "A shipment needs at least one item.");

    public static readonly Error NotPickedUp = Error.Conflict("Shipment.NotPickedUp", "The courier hasn't picked up the parcel yet.");

    public static readonly Error AlreadyPickedUp = Error.Conflict("Shipment.AlreadyPickedUp", "The parcel was already picked up.");

    public static readonly Error AlreadyDelivered = Error.Conflict("Shipment.AlreadyDelivered", "The parcel was already delivered.");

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
/// A parcel for one order and its courier journey: <c>Created → PickedUp → InTransit → Delivered</c>, moving in a
/// straight line from the <see cref="Warehouse"/> to a destination derived from the address. Each status change
/// raises <see cref="ShipmentStatusChanged"/> (streamed to Kafka); position changes don't (they are telemetry).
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
        CreatedAt = now;
        (DestinationLatitude, DestinationLongitude) = Geo.DestinationFor(address);
        (CurrentLatitude, CurrentLongitude) = (Warehouse.Latitude, Warehouse.Longitude);
        ChangeStatus(ShipmentStatus.Created, now);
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

    public double DestinationLatitude { get; private set; }

    public double DestinationLongitude { get; private set; }

    public double CurrentLatitude { get; private set; }

    public double CurrentLongitude { get; private set; }

    /// <summary>Share of the route covered: 0 at the warehouse, 1 at the door.</summary>
    public double Progress { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? PickedUpAt { get; private set; }

    public DateTimeOffset? DeliveredAt { get; private set; }

    public static Result<Shipment> Create(
        Guid orderId,
        Guid customerId,
        DeliveryAddress address,
        IReadOnlyCollection<ShipmentItem> items,
        string trackingNumber,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(address);

        if (items.Count == 0)
        {
            return ShipmentErrors.NoItems;
        }

        var shipment = new Shipment(orderId, customerId, address, trackingNumber, now);
        shipment._items.AddRange(items);
        return shipment;
    }

    public Result PickUp(DateTimeOffset now)
    {
        if (Status == ShipmentStatus.Delivered)
        {
            return ShipmentErrors.AlreadyDelivered;
        }

        if (Status != ShipmentStatus.Created)
        {
            return ShipmentErrors.AlreadyPickedUp;
        }

        PickedUpAt = now;
        ChangeStatus(ShipmentStatus.PickedUp, now);
        return Result.Success();
    }

    /// <summary>Moves the courier <paramref name="step"/> of the route closer; arriving delivers the parcel.</summary>
    public Result Advance(double step, DateTimeOffset now)
    {
        switch (Status)
        {
            case ShipmentStatus.Created:
                return ShipmentErrors.NotPickedUp;
            case ShipmentStatus.Delivered:
                return ShipmentErrors.AlreadyDelivered;
        }

        Progress = Math.Min(1, Progress + step);
        if (Progress > 1 - 1e-9)
        {
            Progress = 1;
        }

        (CurrentLatitude, CurrentLongitude) = Geo.Interpolate(Warehouse.Latitude, Warehouse.Longitude, DestinationLatitude, DestinationLongitude, Progress);
        UpdatedAt = now;

        if (Status == ShipmentStatus.PickedUp)
        {
            ChangeStatus(ShipmentStatus.InTransit, now);
        }

        if (Progress >= 1)
        {
            DeliveredAt = now;
            ChangeStatus(ShipmentStatus.Delivered, now);
        }

        return Result.Success();
    }

    private void ChangeStatus(ShipmentStatus status, DateTimeOffset now)
    {
        Status = status;
        UpdatedAt = now;
        Raise(new ShipmentStatusChanged(Id, OrderId, TrackingNumber, status, now));
    }
}

/// <summary>Where every courier starts (a depot in central Cairo).</summary>
public static class Warehouse
{
    public const double Latitude = 30.0444;
    public const double Longitude = 31.2357;
}

public static class Geo
{
    private const double EarthRadiusKm = 6371;
    private const double KmPerDegreeLatitude = 111.32;

    /// <summary>
    /// A simulated drop-off point 3–15 km from the warehouse, derived from a hash of the address so the same
    /// address always maps to the same place.
    /// </summary>
    public static (double Latitude, double Longitude) DestinationFor(DeliveryAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);

        var key = string.Join('|', address.Street, address.City, address.PostalCode, address.Country).ToUpperInvariant();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        var bearing = BitConverter.ToUInt16(hash, 0) / (double)ushort.MaxValue * 2 * Math.PI;
        var distanceKm = 3 + (BitConverter.ToUInt16(hash, 2) / (double)ushort.MaxValue * 12);

        var latitude = Warehouse.Latitude + (distanceKm * Math.Cos(bearing) / KmPerDegreeLatitude);
        var longitude = Warehouse.Longitude
            + (distanceKm * Math.Sin(bearing) / (KmPerDegreeLatitude * Math.Cos(Warehouse.Latitude * Math.PI / 180)));
        return (latitude, longitude);
    }

    public static (double Latitude, double Longitude) Interpolate(double fromLat, double fromLon, double toLat, double toLon, double fraction) =>
        (fromLat + ((toLat - fromLat) * fraction), fromLon + ((toLon - fromLon) * fraction));

    /// <summary>Great-circle (haversine) distance.</summary>
    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        static double Radians(double degrees) => degrees * Math.PI / 180;

        var dLat = Radians(lat2 - lat1);
        var dLon = Radians(lon2 - lon1);
        var a = (Math.Sin(dLat / 2) * Math.Sin(dLat / 2))
            + (Math.Cos(Radians(lat1)) * Math.Cos(Radians(lat2)) * Math.Sin(dLon / 2) * Math.Sin(dLon / 2));
        return 2 * EarthRadiusKm * Math.Asin(Math.Sqrt(a));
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
