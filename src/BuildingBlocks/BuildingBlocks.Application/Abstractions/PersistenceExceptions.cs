namespace BuildingBlocks.Application.Abstractions;

// Persistence adapters translate provider-specific exceptions (EF Core, SqlClient) into these,
// so the Application and Web layers can react without depending on the database stack.

/// <summary>An optimistic-concurrency check failed: the data changed since it was read.</summary>
public sealed class ConcurrencyConflictException : Exception
{
    public ConcurrencyConflictException()
    {
    }

    public ConcurrencyConflictException(string message)
        : base(message)
    {
    }

    public ConcurrencyConflictException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>An insert or update collided with an existing unique key, usually from a concurrent request.</summary>
public sealed class UniqueConstraintViolationException : Exception
{
    public UniqueConstraintViolationException()
    {
    }

    public UniqueConstraintViolationException(string message)
        : base(message)
    {
    }

    public UniqueConstraintViolationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
