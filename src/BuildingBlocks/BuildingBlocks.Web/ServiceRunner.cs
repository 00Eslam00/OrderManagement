using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;

namespace BuildingBlocks.Web;

/// <summary>
/// How a service process starts, decided by configuration (ADR-0017):
/// <list type="bullet">
/// <item><c>Database:MigrateAndExit=true</c>: apply migrations and seed data, then exit. A release runs this as a
/// one-off job before the new version serves (e.g. <c>docker compose run --rm ordering --Database:MigrateAndExit=true</c>).</item>
/// <item><c>Database:ApplyMigrationsOnStartup=true</c>: migrate, then serve (local development and compose).</item>
/// <item>otherwise: just serve.</item>
/// </list>
/// </summary>
public static class ServiceRunner
{
    public static async Task RunServiceAsync(this WebApplication app, Func<IServiceProvider, Task>? migrate = null)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Configuration.GetValue<bool>("Database:MigrateAndExit"))
        {
            if (migrate is null)
            {
                throw new InvalidOperationException("Database:MigrateAndExit is set, but this service has no database to migrate.");
            }

            // A failure propagates: the process exits non-zero, so the release stops before the new version serves.
            await migrate(app.Services).ConfigureAwait(false);
            return;
        }

        if (migrate is not null && app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
        {
            await migrate(app.Services).ConfigureAwait(false);
        }

        await app.RunAsync().ConfigureAwait(false);
    }
}
