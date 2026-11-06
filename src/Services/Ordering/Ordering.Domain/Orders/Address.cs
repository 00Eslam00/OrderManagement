using BuildingBlocks.Domain;

namespace Ordering.Domain.Orders;

public static class AddressErrors
{
    public static readonly Error Incomplete = Error.Validation(
        "Address.Incomplete", "Street, city, postal code and country are all required.");
}

public sealed class Address : ValueObject
{
    private Address(string street, string city, string postalCode, string country)
    {
        Street = street;
        City = city;
        PostalCode = postalCode;
        Country = country;
    }

    public string Street { get; }

    public string City { get; }

    public string PostalCode { get; }

    public string Country { get; }

    public static Result<Address> Create(string street, string city, string postalCode, string country)
    {
        string[] parts = [street?.Trim() ?? "", city?.Trim() ?? "", postalCode?.Trim() ?? "", country?.Trim() ?? ""];

        return parts.Any(string.IsNullOrEmpty)
            ? AddressErrors.Incomplete
            : new Address(parts[0], parts[1], parts[2], parts[3]);
    }

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Street;
        yield return City;
        yield return PostalCode;
        yield return Country;
    }
}
