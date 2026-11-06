using System.Globalization;
using BuildingBlocks.Domain;

namespace Ordering.Domain.Orders;

public static class MoneyErrors
{
    public static readonly Error NegativeAmount = Error.Validation("Money.NegativeAmount", "Amount cannot be negative.");
    public static readonly Error InvalidCurrency = Error.Validation("Money.InvalidCurrency", "Currency must be a three-letter ISO 4217 code.");
}

public sealed class Money : ValueObject
{
    // Parameter names match the properties so EF Core can bind this constructor.
    private Money(decimal amount, string currency)
    {
        Amount = amount;
        Currency = currency;
    }

    public decimal Amount { get; }

    public string Currency { get; }

    public static Result<Money> Create(decimal amount, string currency)
    {
        if (amount < 0)
        {
            return MoneyErrors.NegativeAmount;
        }

        var code = (currency ?? string.Empty).Trim().ToUpperInvariant();
        if (code.Length != 3 || !code.All(char.IsAsciiLetterUpper))
        {
            return MoneyErrors.InvalidCurrency;
        }

        return new Money(amount, code);
    }

    public static Money Zero(string currency) => Create(0m, currency).Value;

    public Money Add(Money other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.Currency != Currency)
        {
            throw new InvalidOperationException($"Cannot add {other.Currency} to {Currency}.");
        }

        return new Money(Amount + other.Amount, Currency);
    }

    public Money Multiply(int factor) => new(Amount * factor, Currency);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Amount:0.00} {Currency}");

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Amount;
        yield return Currency;
    }
}
