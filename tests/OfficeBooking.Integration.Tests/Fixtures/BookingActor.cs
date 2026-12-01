using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Users;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>
/// Calls <see cref="IBookingService"/> as a given user, the way a request would: an <see cref="HttpContext"/> with the
/// user's app claims is set on <see cref="IHttpContextAccessor"/>, so the real <c>ClaimsAccessScope</c>,
/// <c>HttpContextCurrentActor</c> (audit stamps), correlation id and log enricher are used. Only the clock is replaced.
/// </summary>
/// <remarks>
/// <see cref="Act"/> must be called synchronously in the flow that uses the service (it sets an AsyncLocal). For parallel
/// callers create one actor per task, inside the task.
/// </remarks>
internal sealed class BookingActor : IAsyncDisposable
{
    private readonly IHttpContextAccessor _accessor;
    private readonly AsyncServiceScope _scope;
    private readonly IClock _clock;

    private BookingActor(IHttpContextAccessor accessor, AsyncServiceScope scope, IClock clock, IBookingService service, string correlationId)
    {
        _accessor = accessor;
        _scope = scope;
        _clock = clock;
        Service = service;
        CorrelationId = correlationId;
    }

    public IBookingService Service { get; }

    /// <summary>Request id of this actor (= <c>system_logs.correlation_id</c> / <c>audit_entries.correlation_id</c>).</summary>
    public string CorrelationId { get; }

    public static BookingActor Act(PostgresWebApplicationFactory factory, User user, IClock clock, params Claim[] roleClaims)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(user);

        var identity = new ClaimsIdentity(AppClaimTypes.AuthenticationType);
        identity.AddClaim(new Claim(ClaimTypes.Name, user.DomainUsername));
        identity.AddClaim(new Claim(AppClaimTypes.UserId, user.Id.ToString()));
        identity.AddClaims(roleClaims);
        identity.AddClaims(BookingSiteClaims(factory, user));

        var correlationId = "test-" + Guid.NewGuid().ToString("N");
        var accessor = factory.Services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity), TraceIdentifier = correlationId };

        var scope = factory.Services.CreateAsyncScope();
        var service = ActivatorUtilities.CreateInstance<BookingService>(scope.ServiceProvider, clock);
        return new BookingActor(accessor, scope, clock, service, correlationId);
    }

    /// <summary>Another application service in the same scope and with the same clock (e.g. <c>DeskAvailabilityQueries</c>).</summary>
    public T Create<T>(params object[] dependencies)
        where T : class => ActivatorUtilities.CreateInstance<T>(_scope.ServiceProvider, [_clock, .. dependencies]);

    /// <summary>A registered service of this actor's scope (for services that do not take a clock).</summary>
    public T Resolve<T>()
        where T : notnull => _scope.ServiceProvider.GetRequiredService<T>();

    /// <summary>
    /// The user's site access grants and teams as the claims transformation would add them (T17k, T27): resolved for real,
    /// so test sites granted to "Domain Users" (<see cref="TestData.AddSiteWithDesks"/>) are reachable and teams saved in
    /// the database make the user Group Manager.
    /// </summary>
    private static IEnumerable<Claim> BookingSiteClaims(PostgresWebApplicationFactory factory, User user)
    {
        using var scope = factory.Services.CreateScope();
        var resolver = scope.ServiceProvider.GetRequiredService<IUserAccessResolver>();
        var access = resolver.ResolveAsync(new ProvisionedUser(user.Id, user.ObjectSid, user.DomainUsername, user.DisplayName, user.IsActive))
            .GetAwaiter().GetResult();
        var claims = access.BookingSites.Select(g => new Claim(AppClaimTypes.BookingSite, ClaimsPrincipalExtensions.BookingSiteValue(g.Key, g.Value))).ToList();

        // Teams the user manages as Group Manager (T27), resolved the same way.
        if (access.IsGroupManager)
        {
            claims.Add(new Claim(AppClaimTypes.Role, AppRoles.GroupManager));
            foreach (var (siteId, members) in access.TeamMemberIds)
            {
                claims.Add(new Claim(AppClaimTypes.TeamSite, siteId.ToString()));
                claims.AddRange(members.Select(id => new Claim(AppClaimTypes.TeamMember, ClaimsPrincipalExtensions.TeamMemberValue(siteId, id))));
            }
        }

        return claims;
    }

    public static Claim[] ManagerOf(Guid siteId) =>
        [new(AppClaimTypes.Role, AppRoles.SiteManager), new(AppClaimTypes.ManagedSite, siteId.ToString())];

    public static Claim[] AdminOf(Guid siteId) =>
        [new(AppClaimTypes.Role, AppRoles.SiteAdmin), new(AppClaimTypes.AdminSite, siteId.ToString())];

    public static Claim[] GlobalAdmin() => [new(AppClaimTypes.Role, AppRoles.GlobalAdmin)];

    public async ValueTask DisposeAsync()
    {
        _accessor.HttpContext = null;
        await _scope.DisposeAsync();
    }
}
