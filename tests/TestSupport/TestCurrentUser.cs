using BuildingBlocks.Application.Abstractions;

namespace TestSupport;

/// <summary>An <see cref="ICurrentUser"/> for handler unit tests.</summary>
public sealed class TestCurrentUser(Guid? id, params string[] roles) : ICurrentUser
{
    public static TestCurrentUser Anonymous => new(null);

    public bool IsAuthenticated => Id is not null;

    public Guid? Id { get; } = id;

    public bool IsInRole(string role) => roles.Contains(role);

    public static TestCurrentUser Customer(Guid id) => new(id, Roles.Customer);

    public static TestCurrentUser Support() => new(Guid.NewGuid(), Roles.Support);

    public static TestCurrentUser Admin() => new(Guid.NewGuid(), Roles.Admin);
}
