using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Persistence;
using BuildingBlocks.Web;
using Identity.Api.Auth;
using Identity.Api.Data;
using Identity.Api.Tokens;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

builder.Services.AddDbContext<IdentityDbContext>((sp, options) =>
{
    var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString("Identity")
        ?? throw new InvalidOperationException("Connection string 'Identity' is not configured.");
    options.UseSqlServer(connectionString, sql => sql.ConfigureServiceDefaults(IdentityDbContext.Schema));
});
builder.Services.AddHealthChecks().AddDbContextCheck<IdentityDbContext>("identity-db");

builder.Services
    .AddIdentityCore<AppUser>(options =>
    {
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddRoles<IdentityRole<Guid>>()
    .AddEntityFrameworkStores<IdentityDbContext>();

// Signing key: configured PEM (production: from a secret store), or a generated dev key file (gitignored).
builder.Services.AddSingleton(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var pem = config["Identity:SigningKey:PrivateKeyPem"];
    if (!string.IsNullOrWhiteSpace(pem))
    {
        return SigningKey.FromPem(pem);
    }

    if (!sp.GetRequiredService<IHostEnvironment>().IsDevelopment())
    {
        throw new InvalidOperationException("Identity:SigningKey:PrivateKeyPem must be configured outside Development.");
    }

    return SigningKey.LoadOrCreate(config["Identity:SigningKey:Path"] ?? Path.Combine("keys", "identity-signing.pem"));
});

builder.Services.AddOptions<TokenIssuerOptions>().BindConfiguration(TokenIssuerOptions.Section);
builder.Services.AddSingleton<TokenIssuer>();
builder.Services.AddScoped<AuthService>();
builder.Services.AddSingleton(TimeProvider.System);

// The Identity service validates its own tokens with its own key (no need to fetch its JWKS over HTTP).
builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
    .PostConfigure<SigningKey>((jwt, key) => jwt.TokenValidationParameters.IssuerSigningKey = key.PublicSecurityKey);

var app = builder.Build();

app.UseServiceDefaults("Identity API");

if (app.Configuration.GetValue<bool>("Database:ApplyMigrationsOnStartup"))
{
    await app.Services.MigrateDatabaseAsync<IdentityDbContext>();
    await IdentitySeeder.SeedAsync(app.Services, app.Configuration);
}

app.MapIdentityEndpoints();

await app.RunAsync();

/// <summary>Exposed for WebApplicationFactory in tests.</summary>
public partial class Program;

/// <summary>Creates the roles, and an admin account when "Identity:SeedAdmin" is configured.</summary>
internal static class IdentitySeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration)
    {
        await using var scope = services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
        foreach (var role in new[] { Roles.Customer, Roles.Support, Roles.Admin })
        {
            if (!await roles.RoleExistsAsync(role))
            {
                await roles.CreateAsync(new IdentityRole<Guid>(role));
            }
        }

        var email = configuration["Identity:SeedAdmin:Email"];
        var password = configuration["Identity:SeedAdmin:Password"];
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
        {
            return;
        }

        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByEmailAsync(email) is not null)
        {
            return;
        }

        var admin = new AppUser { UserName = email, Email = email, FullName = "Administrator", CreatedAt = DateTimeOffset.UtcNow };
        var created = await users.CreateAsync(admin, password);
        if (!created.Succeeded)
        {
            throw new InvalidOperationException($"Seeding the admin failed: {string.Join("; ", created.Errors.Select(e => e.Description))}");
        }

        await users.AddToRolesAsync(admin, [Roles.Admin, Roles.Customer]);
    }
}
