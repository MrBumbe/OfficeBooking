using System.Reflection;

namespace OfficeBooking.Web.Ui;

/// <summary>Static application facts shown in the UI (footer).</summary>
public static class AppInfo
{
    public const string Name = "OfficeBooking";

    /// <summary>Informational version without the source-revision suffix (e.g. <c>1.0.0</c>).</summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var version = typeof(AppInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = version.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? version[..plus] : version;
    }
}
