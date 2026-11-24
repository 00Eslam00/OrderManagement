using BuildingBlocks.Domain;

namespace BuildingBlocks.Domain.Tests;

public sealed class ResultTests
{
    private static readonly Error NotFound = Error.NotFound("Order.NotFound", "Order was not found.");

    [Fact]
    public void Success_result_has_no_error()
    {
        var result = Result.Success();

        result.IsSuccess.ShouldBeTrue();
        result.IsFailure.ShouldBeFalse();
        result.Error.ShouldBe(Error.None);
    }

    [Fact]
    public void Failure_result_carries_its_error()
    {
        var result = Result.Failure(NotFound);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(NotFound);
    }

    [Fact]
    public void Failure_cannot_be_created_with_no_error()
    {
        Should.Throw<ArgumentException>(() => Result.Failure(Error.None));
    }

    [Fact]
    public void Successful_generic_result_exposes_its_value()
    {
        Result<int> result = 42;

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(42);
    }

    [Fact]
    public void Accessing_value_of_failed_result_throws()
    {
        Result<int> result = NotFound;

        result.IsFailure.ShouldBeTrue();
        Should.Throw<InvalidOperationException>(() => _ = result.Value);
    }

    [Fact]
    public void Errors_carry_a_type_for_mapping_to_http_status_codes()
    {
        Error.Validation("c", "d").Type.ShouldBe(ErrorType.Validation);
        Error.NotFound("c", "d").Type.ShouldBe(ErrorType.NotFound);
        Error.Conflict("c", "d").Type.ShouldBe(ErrorType.Conflict);
        Error.Failure("c", "d").Type.ShouldBe(ErrorType.Failure);
        Error.Forbidden("c", "d").Type.ShouldBe(ErrorType.Forbidden);
        Error.Unauthorized("c", "d").Type.ShouldBe(ErrorType.Unauthorized);
    }

    [Fact]
    public void Errors_with_same_code_type_and_description_are_equal()
    {
        Error.Conflict("Stock.Insufficient", "x").ShouldBe(Error.Conflict("Stock.Insufficient", "x"));
    }
}
