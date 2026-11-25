namespace OfficeBooking.Application.Admin;

/// <summary>Outcome of an admin use case; page models map it to a response (200/404/403/form errors).</summary>
public enum AdminOutcome
{
    Success,

    /// <summary>The entity does not exist.</summary>
    NotFound,

    /// <summary>The entity exists but is outside the user's <c>IAccessScope</c> (or the role is insufficient).</summary>
    Forbidden,

    /// <summary>Input failed validation; see <see cref="AdminResult.Errors"/>.</summary>
    Invalid,

    /// <summary>Someone else changed the entity since the form was loaded (stale row version).</summary>
    Conflict,
}

/// <summary>Result of an admin command. <see cref="Errors"/> maps input field names ("" = whole form) to messages.</summary>
public class AdminResult
{
    protected AdminResult(AdminOutcome outcome, IReadOnlyDictionary<string, string>? errors = null)
    {
        Outcome = outcome;
        Errors = errors ?? new Dictionary<string, string>();
    }

    public AdminOutcome Outcome { get; }

    public IReadOnlyDictionary<string, string> Errors { get; }

    public bool Succeeded => Outcome == AdminOutcome.Success;

    public static AdminResult Ok() => new(AdminOutcome.Success);

    public static AdminResult NotFound() => new(AdminOutcome.NotFound);

    public static AdminResult Forbidden() => new(AdminOutcome.Forbidden);

    public static AdminResult Conflict() => new(AdminOutcome.Conflict);

    public static AdminResult Invalid(string field, string message) =>
        new(AdminOutcome.Invalid, new Dictionary<string, string> { [field] = message });
}

/// <summary>Admin result carrying a value (the loaded entity view or the id of a created entity).</summary>
public sealed class AdminResult<T> : AdminResult
{
    private AdminResult(AdminOutcome outcome, T? value, IReadOnlyDictionary<string, string>? errors = null)
        : base(outcome, errors)
    {
        Value = value;
    }

    /// <summary>Set when <see cref="AdminResult.Succeeded"/>.</summary>
    public T? Value { get; }

    public static AdminResult<T> Ok(T value) => new(AdminOutcome.Success, value);

    /// <summary>Copies a failed non-generic result.</summary>
    public static AdminResult<T> From(AdminResult failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (failure.Succeeded)
        {
            throw new ArgumentException("Only failed results can be converted without a value.", nameof(failure));
        }

        return new(failure.Outcome, default, failure.Errors);
    }
}
