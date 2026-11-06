using BuildingBlocks.Domain;

namespace BuildingBlocks.Domain.Tests;

public sealed class ValueObjectTests
{
    private sealed class Money(decimal amount, string currency) : ValueObject
    {
        public decimal Amount { get; } = amount;
        public string Currency { get; } = currency;

        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return Amount;
            yield return Currency;
        }
    }

    private sealed class Weight(decimal amount, string currency) : ValueObject
    {
        protected override IEnumerable<object?> GetEqualityComponents()
        {
            yield return amount;
            yield return currency;
        }
    }

    [Fact]
    public void Value_objects_with_same_components_are_equal()
    {
        var a = new Money(10m, "USD");
        var b = new Money(10m, "USD");

        a.ShouldBe(b);
        (a == b).ShouldBeTrue();
        a.GetHashCode().ShouldBe(b.GetHashCode());
    }

    [Theory]
    [InlineData(10, "EUR")]
    [InlineData(11, "USD")]
    public void Value_objects_with_different_components_are_not_equal(decimal amount, string currency)
    {
        var a = new Money(10m, "USD");
        var b = new Money(amount, currency);

        a.ShouldNotBe(b);
        (a != b).ShouldBeTrue();
    }

    [Fact]
    public void Value_objects_of_different_types_are_not_equal_even_with_same_components()
    {
        ValueObject money = new Money(10m, "USD");
        ValueObject weight = new Weight(10m, "USD");

        money.Equals(weight).ShouldBeFalse();
    }

    [Fact]
    public void Value_object_is_not_equal_to_null()
    {
        var a = new Money(10m, "USD");

        a.Equals(null).ShouldBeFalse();
        (a == null).ShouldBeFalse();
        (null == a).ShouldBeFalse();
    }
}
