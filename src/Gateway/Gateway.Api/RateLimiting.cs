using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace Gateway.Api;

/// <summary>Bound from "Gateway:RateLimits".</summary>
public sealed class GatewayRateLimitOptions
{
    public const string Section = "Gateway:RateLimits";

    /// <summary>General API traffic, per signed-in user (or per client address when anonymous).</summary>
    public WindowLimit PerUser { get; set; } = new() { PermitLimit = 100, Window = TimeSpan.FromMinutes(1) };

    /// <summary>Login, registration and refresh, per client address: slows down credential stuffing.</summary>
    public WindowLimit Auth { get; set; } = new() { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) };
}

public sealed class WindowLimit
{
    public int PermitLimit { get; set; }

    public TimeSpan Window { get; set; }
}

internal static class RateLimiting
{
    public const string PerUserPolicy = "per-user";
    public const string AuthPolicy = "auth";

    public static IServiceCollection AddGatewayRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<GatewayRateLimitOptions>().BindConfiguration(GatewayRateLimitOptions.Section);

        services.AddRateLimiter(options =>
        {
            // Partitioned by the *validated* token's subject: a forged token can't borrow someone else's budget,
            // and an invalid one falls back to the client address.
            options.AddPolicy(PerUserPolicy, context =>
            {
                var limit = Settings(context).PerUser;
                var sub = context.User.FindFirstValue("sub");
                var key = sub is not null ? $"user:{sub}" : $"ip:{ClientAddress(context)}";
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => Window(limit));
            });

            options.AddPolicy(AuthPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter($"auth-ip:{ClientAddress(context)}", _ => Window(Settings(context).Auth)));

            options.OnRejected = async (rejected, cancellationToken) =>
            {
                var http = rejected.HttpContext;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    http.Response.Headers.RetryAfter = Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture);
                }

                await http.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status429TooManyRequests,
                        Title = "Too Many Requests",
                        Detail = "Rate limit exceeded. Retry after the time in the Retry-After header.",
                        Extensions = { ["code"] = "RateLimit.Exceeded" },
                    },
                });
            };
        });

        return services;
    }

    private static GatewayRateLimitOptions Settings(HttpContext context) =>
        context.RequestServices.GetRequiredService<IOptions<GatewayRateLimitOptions>>().Value;

    private static string ClientAddress(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static FixedWindowRateLimiterOptions Window(WindowLimit limit) => new()
    {
        PermitLimit = limit.PermitLimit,
        Window = limit.Window,
        QueueLimit = 0, // reject immediately rather than hold connections open
    };
}
