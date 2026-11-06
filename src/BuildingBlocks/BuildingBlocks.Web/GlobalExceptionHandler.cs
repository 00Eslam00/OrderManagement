using BuildingBlocks.Application.Abstractions;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace BuildingBlocks.Web;

/// <summary>
/// Last line of defence for exceptions. Known races become 409, bad requests keep their 4xx status, and
/// everything else is a 500 with no internal details. The exception-handler middleware logs the exception.
/// </summary>
public sealed class GlobalExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);

        var (status, code, detail) = exception switch
        {
            ConcurrencyConflictException =>
                (StatusCodes.Status409Conflict, "Concurrency.Conflict", "The resource was changed by another request. Reload and retry."),
            UniqueConstraintViolationException =>
                (StatusCodes.Status409Conflict, "Concurrency.Duplicate", "A concurrent request already created this resource. Retry to get its result."),
            BadHttpRequestException bad =>
                (bad.StatusCode, "Request.Invalid", "The request could not be read. Check the body and parameters."),
            _ =>
                (StatusCodes.Status500InternalServerError, "Server.Error", "An unexpected error occurred."),
        };

        httpContext.Response.StatusCode = status;
        return await problemDetails.TryWriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            Exception = exception,
            ProblemDetails = new ProblemDetails
            {
                Status = status,
                Detail = detail,
                Extensions = { ["code"] = code },
            },
        }).ConfigureAwait(false);
    }
}
