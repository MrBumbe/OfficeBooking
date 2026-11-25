using Microsoft.AspNetCore.Authorization;

namespace OfficeBooking.Web.Security;

/// <summary>Detects endpoints that allow anonymous access (health, static assets, error/status pages).</summary>
public static class AnonymousEndpoint
{
    /// <summary><c>true</c> when the routed endpoint of <paramref name="context"/> carries <see cref="IAllowAnonymous"/>.</summary>
    public static bool IsCurrent(HttpContext? context) =>
        context?.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null;
}
