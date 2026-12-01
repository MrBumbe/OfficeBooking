using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;

namespace OfficeBooking.Web;

/// <summary>
/// Server configuration file outside the application folder (ADR-028): written by <c>deploy/Install-OfficeBooking.ps1</c>,
/// protected by NTFS ACLs (administrators write, app pool identity read) and kept across redeployments.
/// </summary>
public static class ServerSettings
{
    /// <summary>Environment variable (set on the IIS app pool) holding the absolute path of the settings file.</summary>
    public const string FileVariable = "OFFICEBOOKING_SETTINGS_FILE";

    /// <summary>
    /// Optional file next to the settings file with the <c>DemoLogin</c> section (ADR-044). Kept separate so the
    /// installer, which rewrites the settings file, never touches it, and deleting it switches the demo off.
    /// </summary>
    public const string DemoLoginFileName = "appsettings.DemoLogin.json";

    /// <summary>
    /// Optional file next to the settings file with the <c>ReportMail</c> and <c>Smtp</c> sections (T30, ADR-056). Kept
    /// separate for the same reason: the installer rewrites the settings file and would drop sections it does not manage.
    /// </summary>
    public const string EmailFileName = "appsettings.Email.json";

    /// <summary>
    /// Adds the file named by <see cref="FileVariable"/> as a required JSON source, followed by the optional
    /// <see cref="DemoLoginFileName"/> and <see cref="EmailFileName"/> in the same folder. They are inserted before the
    /// environment variable sources so environment variables and the command line can still override single values.
    /// Does nothing when the variable is not set (development, tests).
    /// </summary>
    public static IConfigurationBuilder AddServerSettingsFile(this IConfigurationBuilder configuration, string? path)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (string.IsNullOrWhiteSpace(path))
        {
            return configuration;
        }

        if (!Path.IsPathFullyQualified(path))
        {
            throw new InvalidOperationException($"'{FileVariable}' must be an absolute path (was '{path}').");
        }

        var source = new JsonConfigurationSource { Path = path, Optional = false, ReloadOnChange = false };
        source.ResolveFileProvider();
        var demoLogin = new JsonConfigurationSource
        {
            Path = Path.Combine(Path.GetDirectoryName(path)!, DemoLoginFileName),
            Optional = true,
            ReloadOnChange = false,
        };
        demoLogin.ResolveFileProvider();
        var email = new JsonConfigurationSource
        {
            Path = Path.Combine(Path.GetDirectoryName(path)!, EmailFileName),
            Optional = true,
            ReloadOnChange = false,
        };
        email.ResolveFileProvider();

        // WebApplicationBuilder also has prefixed (DOTNET_/ASPNETCORE_) environment sources *before* appsettings.json:
        // the file belongs after appsettings.{Environment}.json, i.e. before the last unprefixed environment source.
        var sources = configuration.Sources.ToList();
        var index = sources.FindLastIndex(s => s is EnvironmentVariablesConfigurationSource e && string.IsNullOrEmpty(e.Prefix));
        if (index < 0)
        {
            configuration.Sources.Add(source);
            configuration.Sources.Add(demoLogin);
            configuration.Sources.Add(email);
        }
        else
        {
            configuration.Sources.Insert(index, source);
            configuration.Sources.Insert(index + 1, demoLogin);
            configuration.Sources.Insert(index + 2, email);
        }

        return configuration;
    }
}
