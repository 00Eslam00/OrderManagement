namespace BuildingBlocks.Application.Abstractions;

public static class Roles
{
    public const string Customer = "customer";
    public const string Support = "support";
    public const string Admin = "admin";
}

/// <summary>
/// Who is making the current request, for ownership rules in handlers ("customers see only their own orders").
/// Anonymous outside an HTTP request (message consumers, background workers).
/// </summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    /// <summary>The user id (JWT <c>sub</c>), or null when anonymous.</summary>
    Guid? Id { get; }

    bool IsInRole(string role);
}

public static class CurrentUserExtensions
{
    /// <summary>Support and admin staff may see every customer's data.</summary>
    public static bool IsStaff(this ICurrentUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Support);
    }

    /// <summary>True when the user may see data owned by <paramref name="ownerId"/>.</summary>
    public static bool CanAccess(this ICurrentUser user, Guid ownerId)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.IsStaff() || (user.Id is { } id && id == ownerId);
    }
}
