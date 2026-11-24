using BuildingBlocks.Domain;
using BuildingBlocks.Web;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;

namespace BuildingBlocks.Web.Tests;

public sealed class ProblemMappingTests
{
    [Theory]
    [InlineData(ErrorType.Validation, StatusCodes.Status400BadRequest)]
    [InlineData(ErrorType.NotFound, StatusCodes.Status404NotFound)]
    [InlineData(ErrorType.Conflict, StatusCodes.Status409Conflict)]
    [InlineData(ErrorType.Failure, StatusCodes.Status422UnprocessableEntity)]
    [InlineData(ErrorType.Forbidden, StatusCodes.Status403Forbidden)]
    [InlineData(ErrorType.Unauthorized, StatusCodes.Status401Unauthorized)]
    public void Maps_error_type_to_status_code_with_code_and_detail(ErrorType type, int expectedStatus)
    {
        var error = new Error("Thing.Broken", "The thing is broken.", type);

        var problem = error.ToProblem().ShouldBeOfType<ProblemHttpResult>();

        problem.StatusCode.ShouldBe(expectedStatus);
        problem.ProblemDetails.Detail.ShouldBe("The thing is broken.");
        problem.ProblemDetails.Extensions["code"].ShouldBe("Thing.Broken");
    }

    [Fact]
    public void Maps_validation_error_to_400_with_field_errors_grouped_by_field()
    {
        var error = new ValidationError(
        [
            Error.Validation("Name", "Name is required."),
            Error.Validation("Name", "Name is too long."),
            Error.Validation("Price", "Price must be positive."),
        ]);

        var problem = error.ToProblem().ShouldBeOfType<ProblemHttpResult>();

        problem.StatusCode.ShouldBe(StatusCodes.Status400BadRequest);
        var details = problem.ProblemDetails.ShouldBeOfType<HttpValidationProblemDetails>();
        details.Errors["Name"].ShouldBe(["Name is required.", "Name is too long."]);
        details.Errors["Price"].ShouldBe(["Price must be positive."]);
        details.Extensions["code"].ShouldBe("Validation.General");
    }
}
