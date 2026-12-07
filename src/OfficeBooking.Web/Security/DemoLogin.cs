using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Decides per request whether the demo login applies (enabled + demo host) and whether the demo period is still open,
/// and checks demo credentials (ADR-044).
/// </summary>
public sealed class DemoLoginGate(IOptions<DemoLoginOptions> options, IClock clock)
{
    // Created on first use: the options are validated at startup, the accounts do not change while the app runs.
    private readonly Lazy<string> _dummyHash = new(() => DemoLoginPasswordHasher.CreateDummyHash(options.Value.Accounts.Select(a => a.PasswordHash)));

    public DemoLoginOptions Options => options.Value;

    /// <summary>Hash verified for unknown usernames – same cost as the configured accounts (PT-014).</summary>
    public string DummyHash => _dummyHash.Value;

    /// <summary>Enabled and the request is for a configured demo host: cookie login instead of Windows authentication.</summary>
    public bool IsDemoHost(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return options.Value.MatchesHost(request.Host.Host);
    }

    /// <summary>Enabled and before <see cref="DemoLoginOptions.ExpiresAt"/>.</summary>
    public bool IsOpen => options.Value.Enabled && options.Value.ExpiresAt is { } end && clock.UtcNow < end;

    public DemoLoginAccount? FindBySid(string? sid) =>
        sid is null ? null : options.Value.Accounts.FirstOrDefault(a => string.Equals(a.Sid, sid, StringComparison.OrdinalIgnoreCase));

    /// <summary>The account for valid credentials, otherwise <c>null</c> (same cost for unknown users).</summary>
    public DemoLoginAccount? CheckCredentials(string? username, string? password)
    {
        var name = (username ?? string.Empty).Trim().ToLowerInvariant();
        var account = options.Value.Accounts.FirstOrDefault(a => string.Equals(a.Username, name, StringComparison.Ordinal));
        if (account is null || string.IsNullOrEmpty(password))
        {
            _ = DemoLoginPasswordHasher.Verify(password ?? string.Empty, DummyHash); // burns the time of a real check
            return null;
        }

        return DemoLoginPasswordHasher.Verify(password, account.PasswordHash) ? account : null;
    }

    /// <summary>Principal of a demo session – Windows-like (name + primary SID), so provisioning and roles run unchanged.</summary>
    public static ClaimsPrincipal CreatePrincipal(DemoLoginAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.Name, account.PrincipalName), new Claim(ClaimTypes.PrimarySid, account.Sid.ToUpperInvariant())],
            DemoLoginDefaults.AuthenticationScheme);
        return new ClaimsPrincipal(identity);
    }

    /// <summary>End of a new session: now + session duration, capped at the end of the demo period.</summary>
    public DateTimeOffset SessionEnd()
    {
        var end = clock.UtcNow + options.Value.SessionDuration;
        return options.Value.ExpiresAt is { } demoEnd && demoEnd < end ? demoEnd : end;
    }
}

/// <summary>Answers directory lookups for the demo SIDs from configuration (display name), everything else goes to AD.</summary>
internal sealed class DemoDirectoryService(IDirectoryService inner, IOptions<DemoLoginOptions> options) : IDirectoryService
{
    public Task<DirectoryUser?> FindBySidAsync(string objectSid, CancellationToken cancellationToken = default)
    {
        var account = options.Value.Accounts.FirstOrDefault(a => string.Equals(a.Sid, objectSid, StringComparison.OrdinalIgnoreCase));
        return account is not null
            ? Task.FromResult<DirectoryUser?>(new DirectoryUser(objectSid, account.DisplayName, null, null))
            : inner.FindBySidAsync(objectSid, cancellationToken);
    }

    public Task<IReadOnlyList<string>> GetGroupNamesAsync(string objectSid, CancellationToken cancellationToken = default) =>
        options.Value.Accounts.Any(a => string.Equals(a.Sid, objectSid, StringComparison.OrdinalIgnoreCase))
            ? Task.FromResult<IReadOnlyList<string>>([])
            : inner.GetGroupNamesAsync(objectSid, cancellationToken);

    public Task<bool?> GroupExistsAsync(string groupName, CancellationToken cancellationToken = default) =>
        inner.GroupExistsAsync(groupName, cancellationToken);

    /// <summary>Demo accounts are in no group – only the real directory answers.</summary>
    public Task<IReadOnlyList<string>?> GetGroupMemberSidsAsync(string groupName, CancellationToken cancellationToken = default) =>
        inner.GetGroupMemberSidsAsync(groupName, cancellationToken);
}

/// <summary>Registration of the demo login: cookie scheme, rate limiter, forwarded headers, directory decorator.</summary>
public static partial class DemoLoginSetup
{
    /// <summary>
    /// Validates and binds <c>DemoLogin</c>, adds the cookie scheme and the login rate limiter. Call after
    /// <c>AddAppAuthentication</c> and <c>AddInfrastructure</c> (decorates <see cref="IDirectoryService"/> when enabled).
    /// </summary>
    public static IServiceCollection AddDemoLogin(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(DemoLoginOptions.SectionName);
        var settings = section.Get<DemoLoginOptions>() ?? new DemoLoginOptions();
        var errors = settings.Validate();
        if (errors.Count > 0)
        {
            throw new InvalidOperationException($"Invalid '{DemoLoginOptions.SectionName}' configuration: {string.Join(" ", errors)}");
        }

        services.AddOptions<DemoLoginOptions>().Bind(section);
        services.AddSingleton<DemoLoginGate>();

        new AuthenticationBuilder(services).AddCookie(DemoLoginDefaults.AuthenticationScheme, "Demo login", o =>
        {
            o.Cookie.Name = DemoLoginDefaults.CookieName;
            o.Cookie.HttpOnly = true;
            o.Cookie.SecurePolicy = CookieSecurePolicy.Always;
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.LoginPath = DemoLoginDefaults.LoginPath;
            o.LogoutPath = DemoLoginDefaults.LoginPath;
            o.ExpireTimeSpan = settings.SessionDuration;
            o.SlidingExpiration = true;
            o.Events = new CookieAuthenticationEvents
            {
                // Friendly 403 status page instead of a redirect to an access-denied page.
                OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                },
                OnValidatePrincipal = ValidatePrincipalAsync,
            };
        });

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(DemoLoginDefaults.RateLimitPolicy, context => HttpMethods.IsPost(context.Request.Method)
                ? RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = settings.LoginAttemptsPerWindow, Window = settings.AttemptWindow, QueueLimit = 0 })
                : RateLimitPartition.GetNoLimiter("get"));
            o.OnRejected = (context, _) =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DemoLoginSetup));
                LogRateLimited(logger, context.HttpContext.Connection.RemoteIpAddress?.ToString());
                return ValueTask.CompletedTask;
            };
        });

        if (settings.Enabled)
        {
            // The tunnel client connects over loopback; only loopback proxies are trusted (framework default).
            services.Configure<ForwardedHeadersOptions>(o =>
            {
                o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                o.ForwardLimit = 1;
            });
            DecorateDirectory(services);
        }

        return services;
    }

    /// <summary>Trusts <c>X-Forwarded-For/-Proto</c> from a loopback proxy (the tunnel client) – only when the demo login is enabled.</summary>
    public static IApplicationBuilder UseDemoLoginForwardedHeaders(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.ApplicationServices.GetRequiredService<IOptions<DemoLoginOptions>>().Value.Enabled
            ? app.UseForwardedHeaders()
            : app;
    }

    /// <summary>Ends demo sessions when the demo is disabled/expired, the host is no demo host or the account was removed.</summary>
    private static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var gate = context.HttpContext.RequestServices.GetRequiredService<DemoLoginGate>();
        var sid = context.Principal?.FindFirstValue(ClaimTypes.PrimarySid);
        if (gate.IsOpen && gate.IsDemoHost(context.Request) && gate.FindBySid(sid) is not null)
        {
            return;
        }

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(DemoLoginDefaults.AuthenticationScheme).ConfigureAwait(false);
    }

    private static void DecorateDirectory(IServiceCollection services)
    {
        var descriptor = services.LastOrDefault(d => d.ServiceType == typeof(IDirectoryService))
            ?? throw new InvalidOperationException("AddDemoLogin must be called after AddInfrastructure (no IDirectoryService registered).");
        services.Remove(descriptor);
        services.Add(ServiceDescriptor.Describe(
            typeof(IDirectoryService),
            sp => new DemoDirectoryService(Resolve(sp, descriptor), sp.GetRequiredService<IOptions<DemoLoginOptions>>()),
            descriptor.Lifetime));
    }

    private static IDirectoryService Resolve(IServiceProvider services, ServiceDescriptor descriptor) =>
        (IDirectoryService)(descriptor.ImplementationInstance
            ?? descriptor.ImplementationFactory?.Invoke(services)
            ?? ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType!));

    [LoggerMessage(Level = LogLevel.Warning, Message = "Demo login rate limit hit for {ClientIp}")]
    private static partial void LogRateLimited(ILogger logger, string? clientIp);
}
