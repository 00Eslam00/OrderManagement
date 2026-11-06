using BuildingBlocks.Domain;
using Ordering.Domain.Orders;

namespace Ordering.Domain.Tests;

public sealed class MoneyTests
{
    [Fact]
    public void Creates_money_and_normalizes_currency_to_upper_case()
    {
        var money = Money.Create(12.50m, "usd").Value;

        money.Amount.ShouldBe(12.50m);
        money.Currency.ShouldBe("USD");
    }

    [Fact]
    public void Rejects_negative_amounts()
    {
        Money.Create(-0.01m, "USD").Error.ShouldBe(MoneyErrors.NegativeAmount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("US")]
    [InlineData("USDX")]
    [InlineData("U$D")]
    public void Rejects_currency_that_is_not_a_three_letter_code(string currency)
    {
        Money.Create(1m, currency).Error.ShouldBe(MoneyErrors.InvalidCurrency);
    }

    [Fact]
    public void Adds_money_of_the_same_currency()
    {
        var sum = Money.Create(1.25m, "EUR").Value.Add(Money.Create(2.50m, "EUR").Value);

        sum.ShouldBe(Money.Create(3.75m, "EUR").Value);
    }

    [Fact]
    public void Adding_different_currencies_is_a_programming_error()
    {
        var usd = Money.Create(1m, "USD").Value;
        var eur = Money.Create(1m, "EUR").Value;

        Should.Throw<InvalidOperationException>(() => usd.Add(eur));
    }

    [Fact]
    public void Multiplies_by_a_quantity()
    {
        Money.Create(2.50m, "USD").Value.Multiply(3).ShouldBe(Money.Create(7.50m, "USD").Value);
    }

    [Fact]
    public void Zero_is_zero_in_the_given_currency()
    {
        Money.Zero("gbp").ShouldBe(Money.Create(0m, "GBP").Value);
    }
}

public sealed class QuantityTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Rejects_non_positive_quantities(int value)
    {
        Quantity.Create(value).Error.ShouldBe(QuantityErrors.NotPositive);
    }

    [Fact]
    public void Creates_positive_quantity()
    {
        Quantity.Create(3).Value.Value.ShouldBe(3);
    }
}

public sealed class AddressTests
{
    [Fact]
    public void Creates_address_with_trimmed_parts()
    {
        var address = Address.Create(" 1 Main St ", " Cairo ", " 11511 ", " EG ").Value;

        address.ShouldBe(Address.Create("1 Main St", "Cairo", "11511", "EG").Value);
        address.City.ShouldBe("Cairo");
    }

    [Theory]
    [InlineData("", "Cairo", "11511", "EG")]
    [InlineData("1 Main St", " ", "11511", "EG")]
    [InlineData("1 Main St", "Cairo", "", "EG")]
    [InlineData("1 Main St", "Cairo", "11511", "")]
    public void Rejects_missing_parts(string street, string city, string postalCode, string country)
    {
        var result = Address.Create(street, city, postalCode, country);

        result.Error.ShouldBe(AddressErrors.Incomplete);
        result.Error.Type.ShouldBe(ErrorType.Validation);
    }
}
