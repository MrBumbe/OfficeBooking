namespace OfficeBooking.Application.Common.Security;

/// <summary>
/// Invalidates the per-server cache of signed-in users and their roles (ADR-022 / ADR-024), so role changes and
/// deactivations take effect on the user's next request on this server. Other servers pick changes up when their
/// cache entry expires (<c>Identity:UserCacheDuration</c>).
/// </summary>
public interface IUserAccessCache
{
    /// <summary>Forgets one user (role assignment changed, user deactivated/reactivated).</summary>
    void InvalidateUser(string objectSid);

    /// <summary>Forgets every user (an AD group mapping changed – its members cannot be enumerated).</summary>
    void InvalidateAll();
}

/// <summary>No cache to invalidate (default outside the web host).</summary>
public sealed class NoUserAccessCache : IUserAccessCache
{
    public void InvalidateUser(string objectSid)
    {
    }

    public void InvalidateAll()
    {
    }
}
