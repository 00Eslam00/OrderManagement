namespace BuildingBlocks.Domain;

public enum ErrorType
{
    None,
    Failure,
    Validation,
    NotFound,
    Conflict,
}

/// <summary>An expected, domain-level failure. Exceptions are reserved for bugs and infrastructure faults.</summary>
public record Error(string Code, string Description, ErrorType Type)
{
    public static readonly Error None = new(string.Empty, string.Empty, ErrorType.None);

    public static Error Failure(string code, string description) => new(code, description, ErrorType.Failure);

    public static Error Validation(string code, string description) => new(code, description, ErrorType.Validation);

    public static Error NotFound(string code, string description) => new(code, description, ErrorType.NotFound);

    public static Error Conflict(string code, string description) => new(code, description, ErrorType.Conflict);
}
