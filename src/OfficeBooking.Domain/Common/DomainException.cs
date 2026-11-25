namespace OfficeBooking.Domain.Common;

/// <summary>Base type for expected business failures. Logged as Warning without stack trace.</summary>
public abstract class DomainException : Exception
{
    protected DomainException(string code, string message, Exception? innerException = null)
        : base(message, innerException)
    {
        Code = code;
    }

    /// <summary>Stable machine-readable error code (e.g. <c>Booking.NotActive</c>) for UI mapping and logs.</summary>
    public string Code { get; }
}

/// <summary>Invalid input for a domain operation (empty name, end before start, unknown time zone, ...).</summary>
public sealed class DomainValidationException : DomainException
{
    public DomainValidationException(string code, string message)
        : base(code, message)
    {
    }
}

/// <summary>An operation is not allowed in the entity's current state (e.g. cancelling a cancelled booking).</summary>
public sealed class BusinessRuleException : DomainException
{
    public BusinessRuleException(string code, string message)
        : base(code, message)
    {
    }
}
