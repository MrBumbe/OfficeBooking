using OfficeBooking.Application.Common.Changelog;

namespace OfficeBooking.Web.Ui;

/// <summary>
/// The changelog of this build (T37, ADR-072): <c>CHANGELOG.md</c> is embedded in the web assembly, so a server shows the
/// history of the release it runs – never newer releases. Read and parsed once.
/// </summary>
public static class AppChangelog
{
    /// <summary>Logical name of the embedded resource (OfficeBooking.Web.csproj).</summary>
    public const string ResourceName = "OfficeBooking.CHANGELOG.md";

    private static readonly Lazy<ChangelogDocument> Document = new(Load);

    /// <summary>The history for the running version (stable releases hide <c>[Unreleased]</c>).</summary>
    public static ChangelogDocument Current => Document.Value;

    private static ChangelogDocument Load()
    {
        using var stream = typeof(AppChangelog).Assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return ChangelogDocument.Empty;
        }

        using var reader = new StreamReader(stream);
        return ChangelogParser.Parse(reader.ReadToEnd()).ForBuild(AppInfo.Version);
    }
}
