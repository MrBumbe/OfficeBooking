using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Infrastructure.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Settings.Configuration;

namespace OfficeBooking.Web.Logging;

/// <summary>
/// Logging pipeline (ADR-009, ADR-026): Serilog replaces the default providers. Levels, console and rolling file come from
/// the <c>Serilog</c> configuration section; the <c>system_logs</c> database sink from <c>SystemLogs</c>.
/// </summary>
public static class LoggingSetup
{
    /// <summary>
    /// Sink assemblies usable in the <c>Serilog:WriteTo</c> section. Named explicitly instead of scanning the dependency
    /// context, which depends on the entry assembly (differs under the test host) and on how the app is published.
    /// </summary>
    private static readonly ConfigurationReaderOptions ConfigurationReaderOptions = new(
        typeof(ConsoleLoggerConfigurationExtensions).Assembly,
        typeof(FileLoggerConfigurationExtensions).Assembly);

    public static WebApplicationBuilder AddAppLogging(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<ILogEventEnricher, HttpContextLogEnricher>();
        // Before AddInfrastructure (which only TryAdds a "no correlation id" default): audit entries get the request id.
        builder.Services.AddSingleton<ICorrelationContext, HttpContextCorrelationContext>();
        builder.Services.AddProblemDetails();
        builder.Services.AddExceptionHandler<UnhandledExceptionHandler>();

        var configuration = builder.Configuration;
        // preserveStaticLogger: no global Log.Logger – every host (incl. test hosts in one process) owns its logger and
        // flushes it when the service provider is disposed.
        builder.Services.AddSerilog(
            (services, logger) => logger
                .ReadFrom.Configuration(configuration, ConfigurationReaderOptions)
                .ReadFrom.Services(services)
                .Enrich.FromLogContext()
                .Enrich.With<ControlCharacterEscapingEnricher>() // last: no log forging through client values (PT-010)
                .WriteTo.SystemLogDatabase(configuration),
            preserveStaticLogger: true);

        return builder;
    }

    /// <summary>
    /// Outside Development: unhandled exceptions are logged by <see cref="UnhandledExceptionHandler"/> (once – the
    /// middleware's own diagnostics log is suppressed) and rendered by <c>/Error</c> or as ProblemDetails.
    /// Development keeps the developer exception page (which logs the exception itself).
    /// </summary>
    public static WebApplication UseAppExceptionHandling(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        if (!app.Environment.IsDevelopment())
        {
            app.UseExceptionHandler(new ExceptionHandlerOptions
            {
                ExceptionHandlingPath = "/Error",
                SuppressDiagnosticsCallback = _ => true,
            });
        }

        return app;
    }

    /// <summary>
    /// One summary event per request ("HTTP GET /x responded 200 in 12 ms"). Levels: 5xx → Warning (the exception itself is
    /// logged at Error by the handler), health checks and static files (path with extension) → Debug, everything else → Information.
    /// </summary>
    public static WebApplication UseAppRequestLogging(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.UseSerilogRequestLogging(options =>
        {
            // Without a global Log.Logger (preserveStaticLogger) the middleware must get the host's logger explicitly.
            options.Logger = app.Services.GetRequiredService<Serilog.ILogger>();
            options.GetLevel = GetRequestLevel;
            options.EnrichDiagnosticContext = (diagnostics, http) =>
            {
                diagnostics.Set(LogProperties.Module, RequestModule);
                diagnostics.Set(LogProperties.Action, http.GetEndpoint()?.DisplayName ?? "Request");
            };
        });
        return app;
    }

    /// <summary><see cref="LogProperties.Module"/> of the per-request summary events.</summary>
    public const string RequestModule = "Http";

    internal static LogEventLevel GetRequestLevel(HttpContext context, double elapsedMilliseconds, Exception? exception)
    {
        if (exception is not null || context.Response.StatusCode >= StatusCodes.Status500InternalServerError)
        {
            return LogEventLevel.Warning;
        }

        var path = context.Request.Path;
        if (path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase)
            || Path.HasExtension(path.Value))
        {
            return LogEventLevel.Debug;
        }

        return LogEventLevel.Information;
    }
}
