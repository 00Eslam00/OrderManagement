using BuildingBlocks.Domain;

namespace Ordering.Domain.Orders;

public static class QuantityErrors
{
    public static readonly Error NotPositive = Error.Validation("Quantity.NotPositive", "Quantity must be greater than zero.");
}

public sealed class Quantity : ValueObject
{
    private Quantity(int value) => Value = value;

    public int Value { get; }

    public static Result<Quantity> Create(int value) =>
        value > 0 ? new Quantity(value) : QuantityErrors.NotPositive;

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Value;
    }
}
