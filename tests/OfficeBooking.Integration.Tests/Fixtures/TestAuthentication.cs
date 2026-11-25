using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>
/// Simulates the Windows principal that Negotiate/IIS would produce (name + primary SID) from request headers, so tests
/// can sign in as accounts that do not exist in the database yet and run in any environment (also Production).
/// </summary>
internal static class TestAuthentication
{
    public const string Scheme = "TestWindows";

    public const string SidHeader = "X-Test-Sid";

    public const string NameHeader = "X-Test-Name";

    /// <summary>Makes <see cref="Scheme"/> the default scheme (replaces Negotiate/impersonation selection).</summary>
    public static IWebHostBuilder UseTestWindowsAuthentication(this IWebHostBuilder builder) =>
        builder.ConfigureTestServices(services => services
            .AddAuthentication(Scheme)
            .AddScheme<AuthenticationSchemeOptions, Handler>(Scheme, null));

    public static void SignInAs(this HttpClient client, string objectSid, string domainUsername)
    {
        client.DefaultRequestHeaders.Remove(SidHeader);
        client.DefaultRequestHeaders.Remove(NameHeader);
        client.DefaultRequestHeaders.Add(SidHeader, objectSid);
        client.DefaultRequestHeaders.Add(NameHeader, domainUsername);
    }

    /// <summary>A unique fake SID for a new account.</summary>
    public static string NewSid() => $"S-1-5-21-7-8-9-{Random.Shared.NextInt64(100_000, 999_999_999)}";

    private sealed class Handler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var sid = Request.Headers[SidHeader].ToString();
            var name = Request.Headers[NameHeader].ToString();
            if (string.IsNullOrEmpty(sid) || string.IsNullOrEmpty(name))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.PrimarySid, sid)], "Negotiate");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}

/// <summary>Settable clock for time-dependent tests.</summary>
internal sealed class FakeClock(DateTimeOffset now) : IClock
{
    public DateTimeOffset UtcNow { get; set; } = now;
}
