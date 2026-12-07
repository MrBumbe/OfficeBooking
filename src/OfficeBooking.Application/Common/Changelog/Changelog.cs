namespace OfficeBooking.Application.Common.Changelog;

/// <summary>
/// The release history shown on the changelog page (T37, ADR-072): <c>CHANGELOG.md</c> in Keep a Changelog format, embedded
/// in the build. Releases are newest first, as in the file.
/// </summary>
public sealed record ChangelogDocument(IReadOnlyList<ChangelogRelease> Releases)
{
    public static ChangelogDocument Empty { get; } = new([]);

    /// <summary>
    /// The history as the running build should show it: a stable release (<c>X.Y.Z</c>) hides <c>[Unreleased]</c> – it is
    /// not part of that release –, dev and pre-release builds (<c>0.0.0-dev</c>, <c>1.3.0-rc.1</c>) show it. An empty
    /// <c>[Unreleased]</c> is never shown.
    /// </summary>
    public ChangelogDocument ForBuild(string? runningVersion)
    {
        var stable = IsStable(runningVersion);
        return new ChangelogDocument(Releases.Where(r => !r.IsUnreleased || (!stable && !r.IsEmpty)).ToList());
    }

    /// <summary><c>true</c> for <c>X.Y.Z</c> without a pre-release suffix.</summary>
    public static bool IsStable(string? version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Contains('-', StringComparison.Ordinal))
        {
            return false;
        }

        var parts = version.Split('.');
        return parts.Length == 3 && parts.All(p => p.Length > 0 && p.All(char.IsAsciiDigit));
    }
}

/// <summary>One release heading: <c>## [1.2.0] - 2026-12-03</c>, or <c>## [Unreleased]</c> (<see cref="Version"/> null).</summary>
/// <param name="Version">The version, <c>null</c> for <c>[Unreleased]</c>.</param>
/// <param name="Date">The release date, when the heading has one.</param>
/// <param name="Notes">Paragraphs directly under the heading (e.g. "First release.").</param>
/// <param name="Groups">Added / Changed / Fixed / ... in file order.</param>
public sealed record ChangelogRelease(
    string? Version,
    DateOnly? Date,
    IReadOnlyList<ChangelogText> Notes,
    IReadOnlyList<ChangelogGroup> Groups)
{
    public bool IsUnreleased => Version is null;

    public bool IsEmpty => Notes.Count == 0 && Groups.All(g => g.Items.Count == 0);
}

/// <summary>A <c>### Added</c> (etc.) group and its bullet items.</summary>
public sealed record ChangelogGroup(string Name, IReadOnlyList<ChangelogText> Items);

/// <summary>A line of text split into plain text, <c>code</c>, <b>strong</b> and link parts.</summary>
public sealed record ChangelogText(IReadOnlyList<ChangelogInline> Parts)
{
    /// <summary>The text without formatting (tests, accessible names).</summary>
    public string PlainText => string.Concat(Parts.Select(p => p.Text));
}

public enum ChangelogInlineKind
{
    Text,
    Code,
    Strong,
    Link,
}

/// <param name="Kind">How the part is shown.</param>
/// <param name="Text">The visible text (never HTML – encoded when rendered).</param>
/// <param name="Url">Absolute http(s) URL for <see cref="ChangelogInlineKind.Link"/>; <c>null</c> otherwise.</param>
public sealed record ChangelogInline(ChangelogInlineKind Kind, string Text, Uri? Url = null);
