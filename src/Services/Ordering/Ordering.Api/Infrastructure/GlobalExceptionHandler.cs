using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Ordering.Api.Infrastructure;

/// <summary>
/// Last line of defence for unexpected exceptions. Known database races become 409; everything else is a
/// 500 with no internal details leaked. (The MediatR logging behavior has already logged the exception.)
/// </summary>
internal sealed class GlobalExceptionHandler(IProblemDetailsService problemDetails) : IExceptionHandler
{
    // SQL Server: 2627 = unique constraint, 2601 = unique index.
    private static readonly int[] UniqueViolationNumbers = [2627, 2601];

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        var (status, code, detail) = exception switch
        {
            DbUpdateConcurrencyException =>
                (StatusCodes.Status409Conflict, "Concurrency.Conflict", "The resource was changed by another request. Reload and retry."),
            DbUpdateException { InnerException: SqlException sql } when UniqueViolationNumbers.Contains(sql.Number) =>
                (StatusCodes.Status409Conflict, "Concurrency.Duplicate", "A concurrent request already created this resource. Retry to get its result."),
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
