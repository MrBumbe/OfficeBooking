using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Bookings;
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

        var correlationId = "test-" + Guid.NewGuid().ToString("N");
        var accessor = factory.Services.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity), TraceIdentifier = correlationId };

        var scope = factory.Services.CreateAsyncScope();
        var service = ActivatorUtilities.CreateInstance<BookingService>(scope.ServiceProvider, clock);
        return new BookingActor(accessor, scope, clock, service, correlationId);
    }

    /// <summary>Another application service in the same scope and with the same clock (e.g. <c>DeskAvailabilityQueries</c>).</summary>
    public T Create<T>()
        where T : class => ActivatorUtilities.CreateInstance<T>(_scope.ServiceProvider, _clock);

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
