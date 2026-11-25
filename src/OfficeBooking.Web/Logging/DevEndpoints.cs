using OfficeBooking.Infrastructure;

namespace OfficeBooking.Web.Logging;

/// <summary>Diagnostics endpoints for Development/Testing only (not mapped in other environments → 404).</summary>
public static class DevEndpoints
{
    public const string ThrowPath = "/Dev/Throw";

    public const string ThrowMessage = "Forced test exception (Dev/Throw)";

    /// <summary>
    /// <c>GET /Dev/Throw</c> throws an unhandled exception – to verify error logging (database + file) and the friendly
    /// error page / ProblemDetails. Requires a signed-in user like every other page.
    /// </summary>
    public static WebApplication MapDevEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment(DependencyInjection.TestingEnvironment))
        {
            app.MapGet(ThrowPath, ThrowForcedException);
        }

        return app;
    }

    private static IResult ThrowForcedException() => throw new InvalidOperationException(ThrowMessage);
}
