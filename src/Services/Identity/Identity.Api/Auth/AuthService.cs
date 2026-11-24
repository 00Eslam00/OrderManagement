using BuildingBlocks.Application.Abstractions;
using BuildingBlocks.Domain;
using Identity.Api.Data;
using Identity.Api.Tokens;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Identity.Api.Auth;

public sealed record TokenPair(string AccessToken, DateTimeOffset AccessTokenExpiresAt, string RefreshToken, DateTimeOffset RefreshTokenExpiresAt);

public sealed record UserProfile(Guid Id, string Email, string FullName, IReadOnlyList<string> Roles);

public static class IdentityErrors
{
    // Same error for unknown email and wrong password: don't reveal which accounts exist.
    public static readonly Error InvalidCredentials = Error.Unauthorized("Identity.InvalidCredentials", "Email or password is incorrect.");

    public static readonly Error LockedOut = Error.Forbidden("Identity.LockedOut", "Too many failed attempts. Try again later.");

    public static readonly Error InvalidRefreshToken = Error.Unauthorized("Identity.InvalidRefreshToken", "The refresh token is invalid or expired. Log in again.");

    public static readonly Error RefreshTokenReused = Error.Unauthorized(
        "Identity.RefreshTokenReused", "This refresh token was already used. All sessions from that login were signed out.");

    public static readonly Error DuplicateEmail = Error.Conflict("Identity.DuplicateEmail", "An account with this email already exists.");

    public static readonly Error UnknownRole = Error.Validation("Identity.UnknownRole", $"Role must be one of: {Roles.Customer}, {Roles.Support}, {Roles.Admin}.");

    public static Error UserNotFound(Guid id) => Error.NotFound("Identity.UserNotFound", $"User '{id}' was not found.");
}

/// <summary>Registration, login, refresh-token rotation, logout and role management.</summary>
public sealed class AuthService(
    UserManager<AppUser> users,
    IdentityDbContext db,
    TokenIssuer tokens,
    IOptions<TokenIssuerOptions> options,
    TimeProvider clock)
{
    private static readonly string[] AssignableRoles = [Roles.Customer, Roles.Support, Roles.Admin];

    public async Task<Result<Guid>> RegisterAsync(string email, string password, string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName) || fullName.Trim().Length > 100)
        {
            return new ValidationError([Error.Validation("FullName", "Full name is required (at most 100 characters).")]);
        }

        var user = new AppUser { UserName = email, Email = email, FullName = fullName.Trim(), CreatedAt = clock.GetUtcNow() };
        var created = await users.CreateAsync(user, password ?? string.Empty);
        if (!created.Succeeded)
        {
            return ToError(created);
        }

        await users.AddToRoleAsync(user, Roles.Customer);
        return user.Id;
    }

    public async Task<Result<TokenPair>> LoginAsync(string email, string password)
    {
        var user = await users.FindByEmailAsync(email ?? string.Empty);
        if (user is null)
        {
            return IdentityErrors.InvalidCredentials;
        }

        if (await users.IsLockedOutAsync(user))
        {
            return IdentityErrors.LockedOut;
        }

        if (!await users.CheckPasswordAsync(user, password ?? string.Empty))
        {
            await users.AccessFailedAsync(user); // locks the account after MaxFailedAccessAttempts
            return await users.IsLockedOutAsync(user) ? IdentityErrors.LockedOut : IdentityErrors.InvalidCredentials;
        }

        await users.ResetAccessFailedCountAsync(user);
        return await IssueAsync(user, familyId: Guid.CreateVersion7(), replacing: null);
    }

    public async Task<Result<TokenPair>> RefreshAsync(string refreshToken)
    {
        var stored = await FindAsync(refreshToken);
        if (stored is null || stored.ExpiresAt <= clock.GetUtcNow())
        {
            return IdentityErrors.InvalidRefreshToken;
        }

        if (stored.RevokedAt is not null)
        {
            if (stored.ReplacedById is null)
            {
                return IdentityErrors.InvalidRefreshToken; // logged out
            }

            // Already rotated, yet presented again: someone has a copy. Burn the whole family.
            await RevokeFamilyAsync(stored.FamilyId, "reuse-detected");
            return IdentityErrors.RefreshTokenReused;
        }

        var user = await users.FindByIdAsync(stored.UserId.ToString());
        if (user is null || await users.IsLockedOutAsync(user))
        {
            return IdentityErrors.InvalidRefreshToken;
        }

        return await IssueAsync(user, stored.FamilyId, replacing: stored);
    }

    public async Task LogoutAsync(string refreshToken)
    {
        if (await FindAsync(refreshToken) is { } stored)
        {
            await RevokeFamilyAsync(stored.FamilyId, "logout");
        }
    }

    public async Task<Result<UserProfile>> GetProfileAsync(Guid userId)
    {
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return IdentityErrors.UserNotFound(userId);
        }

        var roles = await users.GetRolesAsync(user);
        return new UserProfile(user.Id, user.Email!, user.FullName, [.. roles.Order(StringComparer.Ordinal)]);
    }

    public async Task<Result> AssignRoleAsync(Guid userId, string role)
    {
        if (!AssignableRoles.Contains(role))
        {
            return IdentityErrors.UnknownRole;
        }

        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null)
        {
            return IdentityErrors.UserNotFound(userId);
        }

        if (!await users.IsInRoleAsync(user, role))
        {
            await users.AddToRoleAsync(user, role);
        }

        return Result.Success();
    }

    private async Task<TokenPair> IssueAsync(AppUser user, Guid familyId, RefreshToken? replacing)
    {
        var now = clock.GetUtcNow();
        var roles = await users.GetRolesAsync(user);
        var (accessToken, accessExpiresAt) = tokens.CreateAccessToken(user.Id, user.Email!, user.FullName, roles.Order(StringComparer.Ordinal));

        var refreshToken = TokenIssuer.CreateRefreshToken();
        var stored = new RefreshToken
        {
            UserId = user.Id,
            FamilyId = familyId,
            TokenHash = TokenIssuer.Hash(refreshToken),
            CreatedAt = now,
            ExpiresAt = now + options.Value.RefreshTokenLifetime,
        };
        db.RefreshTokens.Add(stored);

        if (replacing is not null)
        {
            replacing.RevokedAt = now;
            replacing.ReplacedById = stored.Id;
            replacing.RevokedReason = "rotated";
        }

        await db.SaveChangesAsync();
        return new TokenPair(accessToken, accessExpiresAt, refreshToken, stored.ExpiresAt);
    }

    private Task<RefreshToken?> FindAsync(string refreshToken) =>
        string.IsNullOrWhiteSpace(refreshToken)
            ? Task.FromResult<RefreshToken?>(null)
            : db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == TokenIssuer.Hash(refreshToken));

    private async Task RevokeFamilyAsync(Guid familyId, string reason)
    {
        var now = clock.GetUtcNow();
        await db.RefreshTokens
            .Where(t => t.FamilyId == familyId && t.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.RevokedAt, now).SetProperty(t => t.RevokedReason, reason));
    }

    private static Error ToError(IdentityResult result)
    {
        if (result.Errors.Any(e => e.Code is "DuplicateEmail" or "DuplicateUserName"))
        {
            return IdentityErrors.DuplicateEmail;
        }

        return new ValidationError([.. result.Errors.Select(e => Error.Validation(
            e.Code.StartsWith("Password", StringComparison.Ordinal) ? "Password" : "Email",
            e.Description))]);
    }
}
