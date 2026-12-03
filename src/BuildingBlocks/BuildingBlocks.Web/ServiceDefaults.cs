using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Scalar.AspNetCore;

namespace BuildingBlocks.Web;

/// <summary>The HTTP conventions every service shares, so each Program.cs only wires its own features.</summary>
public static class ServiceDefaults
{
    public static WebApplicationBuilder AddServiceDefaults(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
        builder.Services.AddOpenApi();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddServiceAuthentication();
        builder.Services.AddHealthChecks().AddCheck<ShutdownHealthCheck>("shutdown");
        builder.AddServiceTelemetry();

        // Time to drain in-flight requests and messages after SIGTERM before the host gives up (ADR-0016).
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = builder.Configuration.GetValue("Shutdown:Timeout", TimeSpan.FromSeconds(30)));
        return builder;
    }

    /// <summary>Call straight after <c>Build()</c>, so exception handling wraps every endpoint.</summary>
    public static WebApplication UseServiceDefaults(this WebApplication app, string apiTitle)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();

        if (!app.Environment.IsProduction())
        {
            app.MapOpenApi().AllowAnonymous();
            app.MapScalarApiReference(o => o.WithTitle(apiTitle)).AllowAnonymous();
        }

        app.MapHealthProbes();
        return app;
    }
}
