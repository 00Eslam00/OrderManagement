namespace BuildingBlocks.Domain;

/// <summary>Aggregates several field-level validation errors. Each inner error's Code is the field name.</summary>
public sealed record ValidationError(IReadOnlyList<Error> Errors)
    : Error("Validation.General", "One or more validation errors occurred.", ErrorType.Validation);
