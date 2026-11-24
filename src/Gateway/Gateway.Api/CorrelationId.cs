using System.Text.RegularExpressions;

namespace Gateway.Api;

/// <summary>
/// Gives every request an <c>X-Correlation-Id</c>: the caller's, if well-formed, otherwise a new GUID. It is
/// forwarded to the service (YARP copies request headers) and returned to the caller, so one id ties together the
/// client's report, the gateway log and every service log for that request.
/// </summary>
internal sealed partial class CorrelationIdMiddleware(RequestDelegate next)
{
    public const string Header = "X-Correlation-Id";

    public Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers[Header].ToString();
        if (!WellFormed().IsMatch(correlationId))
        {
            // Never echo arbitrary client input into logs and headers.
            correlationId = Guid.NewGuid().ToString();
            context.Request.Headers[Header] = correlationId;
        }

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[Header] = correlationId;
            return Task.CompletedTask;
        });

        return next(context);
    }

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex WellFormed();
}
