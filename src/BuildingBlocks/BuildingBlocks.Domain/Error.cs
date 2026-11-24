namespace BuildingBlocks.Domain;

public enum ErrorType
{
    None,
    Failure,
    Validation,
    NotFound,
    Conflict,
    Forbidden,
    Unauthorized,
}

/// <summary>An expected, domain-level failure. Exceptions are reserved for bugs and infrastructure faults.</summary>
public record Error(string Code, string Description, ErrorType Type)
{
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.None);

    public static Error Failure(string code, string description) => new(code, description, ErrorType.Failure);

    public static Error Validation(string code, string description) => new(code, description, ErrorType.Validation);

    public static Error NotFound(string code, string description) => new(code, description, ErrorType.NotFound);

    public static Error Conflict(string code, string description) => new(code, description, ErrorType.Conflict);

    /// <summary>The caller is known but may not do this. Prefer NotFound when even revealing existence would leak.</summary>
    public static Error Forbidden(string code, string description) => new(code, description, ErrorType.Forbidden);

    /// <summary>The caller couldn't be authenticated (e.g. wrong credentials, invalid refresh token).</summary>
    public static Error Unauthorized(string code, string description) => new(code, description, ErrorType.Unauthorized);
}
