using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;
using OfficeBooking.Application.Common.Logging;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Request guard for the demo login (ADR-044, ADR-069, T36h – pentest PT-015). Registered before authentication:
/// <list type="bullet">
/// <item>On a demo host, a request with a Windows authentication header (<c>Negotiate</c>, <c>NTLM</c>, <c>Kerberos</c>)
/// gets a bare <c>400</c>: the Negotiate handler processes such a header on every request, whatever scheme the request
/// uses, and its challenge would reveal computer/domain names to internet visitors (defence in depth for Kestrel; on
/// IIS the tunnel's own anonymous-only site keeps the server from answering the handshake).</item>
/// <item>On the dedicated demo site (<see cref="DemoLoginOptions.DedicatedSite"/>) every other host gets <c>404</c>,
/// except <c>/health</c>.</item>
/// </list>
/// </summary>
public sealed partial class DemoHostGuardMiddleware(RequestDelegate next, DemoLoginGate gate, ILogger<DemoHostGuardMiddleware> logger)
{
    private static readonly string[] WindowsSchemes = ["Negotiate", "NTLM", "Kerberos"];

    public Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!gate.IsDemoHost(context.Request))
        {
            if (gate.Options.DedicatedSite && !context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return Task.CompletedTask;
            }

            return next(context);
        }

        if (WindowsSchemeIn(context.Request.Headers[HeaderNames.Authorization]) is { } scheme)
        {
            using var _ = logger.BeginOperation("Identity", "DemoLogin");
            LogWindowsAuthRejected(logger, scheme);
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return Task.CompletedTask;
        }

        return next(context);
    }

    /// <summary>The Windows scheme (fixed spelling, safe to log) named by any Authorization value, otherwise <c>null</c>.</summary>
    internal static string? WindowsSchemeIn(IEnumerable<string?> values)
    {
        foreach (var value in values)
        {
            var token = (value ?? string.Empty).TrimStart();
            var end = token.IndexOf(' ', StringComparison.Ordinal);
            var name = end < 0 ? token : token[..end];
            var match = Array.Find(WindowsSchemes, s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Windows authentication header ({Scheme}) rejected on the demo host")]
    private static partial void LogWindowsAuthRejected(ILogger logger, string scheme);
}

public static class DemoHostGuardExtensions
{
    /// <summary>Adds <see cref="DemoHostGuardMiddleware"/> when the demo login is enabled or this is the dedicated demo site.</summary>
    public static IApplicationBuilder UseDemoHostGuard(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var options = app.ApplicationServices.GetRequiredService<IOptions<DemoLoginOptions>>().Value;
        return options.Enabled || options.DedicatedSite ? app.UseMiddleware<DemoHostGuardMiddleware>() : app;
    }
}
