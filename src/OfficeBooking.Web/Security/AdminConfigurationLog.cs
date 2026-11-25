using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Security;

namespace OfficeBooking.Web.Security;

/// <summary>
/// Logs the administrator sources that come from server configuration once at startup (ADR-025), so a tampered or
/// forgotten entry is visible in the System Logs: Global Admin groups at Information, bootstrap admins at Warning.
/// </summary>
public static class AdminConfigurationLog
{
    public const string Module = "Security";

    public const string Action = "Startup";

    public static void LogAdminConfiguration(this IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var options = services.GetRequiredService<IOptions<AdminAccessOptions>>().Value;
        var logger = services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AdminConfigurationLog).FullName!);
        using var scope = logger.BeginOperation(Module, Action);

        // Joined into one string: a list would be rendered as JSON, escaping the backslash in DOMAIN\name.
        var groups = options.GlobalAdminGroups.Where(g => !string.IsNullOrWhiteSpace(g)).ToList();
        if (groups.Count > 0)
        {
            logger.LogInformation("Global Admin AD groups from server configuration: {GlobalAdminGroups}", string.Join(", ", groups));
        }
        else
        {
            logger.LogInformation("No Global Admin AD groups in server configuration");
        }

        var bootstrap = options.BootstrapGlobalAdmins.Where(a => !string.IsNullOrWhiteSpace(a)).ToList();
        if (bootstrap.Count > 0)
        {
            logger.LogWarning(
                "Bootstrap Global Admins configured: {BootstrapGlobalAdmins} – effective only while no user holds a Global Admin " +
                "assignment; remove the entries once a permanent admin is assigned", string.Join(", ", bootstrap));
        }
    }
}
