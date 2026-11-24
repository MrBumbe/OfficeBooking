namespace OfficeBooking.Domain.Common;

/// <summary>Source of the current time. Never use <c>DateTime.Now</c>/<c>UtcNow</c> in domain or application code.</summary>
public interface IClock
{
    /// <summary>Current instant, offset zero (UTC).</summary>
    DateTimeOffset UtcNow { get; }
}
