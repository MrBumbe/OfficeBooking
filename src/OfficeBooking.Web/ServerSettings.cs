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
    /// Adds the file named by <see cref="FileVariable"/> as a required JSON source. It is inserted before the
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

        // WebApplicationBuilder also has prefixed (DOTNET_/ASPNETCORE_) environment sources *before* appsettings.json:
        // the file belongs after appsettings.{Environment}.json, i.e. before the last unprefixed environment source.
        var sources = configuration.Sources.ToList();
        var index = sources.FindLastIndex(s => s is EnvironmentVariablesConfigurationSource e && string.IsNullOrEmpty(e.Prefix));
        if (index < 0)
        {
            configuration.Sources.Add(source);
        }
        else
        {
            configuration.Sources.Insert(index, source);
        }

        return configuration;
    }
}
