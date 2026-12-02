using System.Reflection;
using OfficeBooking.Application.Common.Branding;

namespace OfficeBooking.Web.Ui;

/// <summary>Static application facts shown in the UI (footer). The name shown to users comes from <see cref="IBrandingProvider"/>.</summary>
public static class AppInfo
{
    /// <summary>The product name – shown next to the version, also when a custom app name is set (T31).</summary>
    public const string ProductName = AppBranding.DefaultName;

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
