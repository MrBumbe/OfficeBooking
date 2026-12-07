using OfficeBooking.Application.Common.Changelog;

namespace OfficeBooking.Application.Tests.Common;

/// <summary>Changelog parsing and the per-build view (T37, ADR-072); also checks the repository's own CHANGELOG.md.</summary>
public class ChangelogTests
{
    private const string Sample = """
        # Changelog

        Intro text that is not shown.

        ## [Unreleased]

        ### Fixed

        - Pending fix.

        ## [1.2.0] - 2026-12-03

        First line of a note
        continues here.

        ### Added

        - Feature with `code`, **strong** and a [link](https://example.com/a).
        * Star bullet that wraps
          onto a second line.

        ### Fixed

        - A fix.

        ## [1.0.0] - 2026-11-30

        - Bullet without a group is a note.

        [Unreleased]: https://example.com/compare/v1.2.0...HEAD
        [1.2.0]: https://example.com/compare/v1.0.0...v1.2.0
        """;

    [Fact]
    public void Parse_ReadsReleasesGroupsItemsAndNotes()
    {
        var doc = ChangelogParser.Parse(Sample);

        Assert.Equal([null, "1.2.0", "1.0.0"], doc.Releases.Select(r => r.Version));
        var unreleased = doc.Releases[0];
        Assert.True(unreleased.IsUnreleased);
        Assert.Null(unreleased.Date);
        Assert.Equal("Pending fix.", Assert.Single(Assert.Single(unreleased.Groups).Items).PlainText);

        var release = doc.Releases[1];
        Assert.Equal(new DateOnly(2026, 12, 3), release.Date);
        Assert.Equal("First line of a note continues here.", Assert.Single(release.Notes).PlainText);
        Assert.Equal(["Added", "Fixed"], release.Groups.Select(g => g.Name));
        Assert.Equal(
            ["Feature with code, strong and a link.", "Star bullet that wraps onto a second line."],
            release.Groups[0].Items.Select(i => i.PlainText));

        var oldest = doc.Releases[2];
        Assert.Empty(oldest.Groups);
        Assert.Equal("Bullet without a group is a note.", Assert.Single(oldest.Notes).PlainText);
    }

    [Fact]
    public void Parse_SkipsIntroAndLinkReferences()
    {
        var doc = ChangelogParser.Parse(Sample);

        var all = doc.Releases.SelectMany(r => r.Notes.Concat(r.Groups.SelectMany(g => g.Items))).Select(t => t.PlainText);
        Assert.DoesNotContain(all, t => t.Contains("Intro", StringComparison.Ordinal) || t.Contains("compare", StringComparison.Ordinal));
    }

    [Fact]
    public void Parse_InlineParts()
    {
        var item = ChangelogParser.Parse(Sample).Releases[1].Groups[0].Items[0];

        Assert.Equal(
            [
                (ChangelogInlineKind.Text, "Feature with "),
                (ChangelogInlineKind.Code, "code"),
                (ChangelogInlineKind.Text, ", "),
                (ChangelogInlineKind.Strong, "strong"),
                (ChangelogInlineKind.Text, " and a "),
                (ChangelogInlineKind.Link, "link"),
                (ChangelogInlineKind.Text, "."),
            ],
            item.Parts.Select(p => (p.Kind, p.Text)));
        Assert.Equal(new Uri("https://example.com/a"), item.Parts[5].Url);
    }

    [Theory]
    [InlineData("[x](javascript:alert(1))")]
    [InlineData("[x](data:text/html,hi)")]
    [InlineData("[x](/relative/path)")]
    public void ParseInline_OnlyHttpLinksBecomeLinks(string text)
    {
        var parts = ChangelogParser.ParseInline(text).Parts;

        Assert.All(parts, p => Assert.Equal(ChangelogInlineKind.Text, p.Kind));
        Assert.All(parts, p => Assert.Null(p.Url));
        Assert.StartsWith("x", string.Concat(parts.Select(p => p.Text)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Unclosed `code")]
    [InlineData("Unclosed **strong")]
    [InlineData("Not a [link] here")]
    [InlineData("<script>alert(1)</script>")]
    public void ParseInline_UnmatchedMarkersAndHtmlStayText(string text)
    {
        var part = Assert.Single(ChangelogParser.ParseInline(text).Parts);

        Assert.Equal(ChangelogInlineKind.Text, part.Kind);
        Assert.Equal(text, part.Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("# Changelog\n\nNo releases yet.")]
    public void Parse_NothingToShow_IsEmpty(string? markdown)
    {
        Assert.Empty(ChangelogParser.Parse(markdown).Releases);
    }

    [Theory]
    [InlineData("1.2.0", false)]
    [InlineData("10.20.30", false)]
    [InlineData("0.0.0-dev", true)]
    [InlineData("1.2.1-rc.1", true)]
    [InlineData("1.2.1-t36h", true)]
    [InlineData(null, true)]
    [InlineData("", true)]
    public void ForBuild_StableReleaseHidesUnreleased_OtherBuildsShowIt(string? version, bool showsUnreleased)
    {
        var doc = ChangelogParser.Parse(Sample).ForBuild(version);

        Assert.Equal(showsUnreleased, doc.Releases.Any(r => r.IsUnreleased));
        Assert.Contains(doc.Releases, r => r.Version == "1.2.0");
    }

    [Fact]
    public void ForBuild_EmptyUnreleased_IsNeverShown()
    {
        var doc = ChangelogParser.Parse("## [Unreleased]\n\n### Added\n\n## [1.0.0] - 2026-11-30\n\n- First.\n")
            .ForBuild("0.0.0-dev");

        Assert.Equal(["1.0.0"], doc.Releases.Select(r => r.Version));
    }

    /// <summary>The repository's CHANGELOG.md follows the rules the page and the release workflow rely on.</summary>
    [Fact]
    public void RepositoryChangelog_FollowsTheFormat()
    {
        var doc = ChangelogParser.Parse(File.ReadAllText(FindRepositoryChangelog()));
        string[] groups = ["Added", "Changed", "Deprecated", "Removed", "Fixed", "Security"];

        Assert.NotEmpty(doc.Releases);
        Assert.True(doc.Releases[0].IsUnreleased, "The first section must be [Unreleased].");
        Assert.Single(doc.Releases, r => r.IsUnreleased);

        var released = doc.Releases.Where(r => !r.IsUnreleased).ToList();
        Assert.All(released, r =>
        {
            Assert.True(ChangelogDocument.IsStable(r.Version), $"'{r.Version}' is not X.Y.Z.");
            Assert.NotNull(r.Date);
            Assert.False(r.IsEmpty, $"{r.Version} has no entries.");
        });
        Assert.All(doc.Releases.SelectMany(r => r.Groups), g => Assert.Contains(g.Name, groups));

        // Newest first, by version and by date.
        var versions = released.Select(r => Version.Parse(r.Version!)).ToList();
        Assert.Equal(versions.OrderByDescending(v => v), versions);
        Assert.Equal(released.Select(r => r.Date).OrderByDescending(d => d), released.Select(r => r.Date));
    }

    private static string FindRepositoryChangelog()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "CHANGELOG.md");
            if (File.Exists(path) && File.Exists(Path.Combine(dir.FullName, "OfficeBooking.sln")))
            {
                return path;
            }
        }

        throw new FileNotFoundException("CHANGELOG.md not found above the test output folder.");
    }
}
