using System.Reflection;
using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Application.Common.Branding;

namespace OfficeBooking.Web.Ui;

/// <summary>Static application facts shown in the UI (footer). The name shown to users comes from <see cref="IBrandingProvider"/>.</summary>
public static class AppInfo
{
    /// <summary>The product name – shown next to the version, also when a custom app name is set (T31).</summary>
    public const string ProductName = AppBranding.DefaultName;

    /// <summary>Informational version without the source-revision suffix (e.g. <c>1.0.0</c>; <c>0.0.0-dev</c> locally).</summary>
    public static string Version { get; } = AppVersionText.Parse(
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion).Version;
}
