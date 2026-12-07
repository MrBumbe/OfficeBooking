using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OfficeBooking.Application.Common.Changelog;

/// <summary>
/// Reads the restricted Markdown of <c>CHANGELOG.md</c> (ADR-072): <c>## [version] - date</c> release headings,
/// <c>### group</c> headings, <c>-</c>/<c>*</c> bullets (indented lines continue a bullet), paragraphs, and inline
/// <c>`code`</c>, <c>**strong**</c> and <c>[text](https://...)</c>. Everything before the first release heading (title,
/// introduction) and link reference definitions are skipped. Anything else is kept as plain text – the result never
/// carries HTML, so the page can encode it like any other text.
/// </summary>
public static partial class ChangelogParser
{
    private const string UnreleasedName = "Unreleased";

    public static ChangelogDocument Parse(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return ChangelogDocument.Empty;
        }

        var releases = new List<ChangelogRelease>();
        ReleaseBuilder? release = null;
        GroupBuilder? group = null;
        StringBuilder? block = null;   // the bullet item or paragraph being read
        var blockIsItem = false;

        void EndBlock()
        {
            if (block is null || release is null)
            {
                block = null;
                return;
            }

            var text = ParseInline(block.ToString());
            if (blockIsItem && group is not null)
            {
                group.Items.Add(text);
            }
            else
            {
                release.Notes.Add(text);
            }

            block = null;
        }

        void EndRelease()
        {
            EndBlock();
            if (release is not null)
            {
                releases.Add(release.Build());
            }

            release = null;
            group = null;
        }

        foreach (var rawLine in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            var line = rawLine.TrimEnd();
            var trimmed = line.TrimStart();

            if (trimmed.Length == 0)
            {
                EndBlock();
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                EndRelease();
                release = ReleaseBuilder.FromHeading(line[3..].Trim());
                continue;
            }

            if (release is null || line.StartsWith("# ", StringComparison.Ordinal) || LinkReference().IsMatch(line))
            {
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                EndBlock();
                group = new GroupBuilder(line[4..].Trim());
                release.Groups.Add(group);
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                EndBlock();
                block = new StringBuilder(line[2..].Trim());
                blockIsItem = group is not null;
                continue;
            }

            if (block is not null)
            {
                // Continuation of the current bullet (indented) or paragraph (next line).
                block.Append(' ').Append(trimmed);
                continue;
            }

            block = new StringBuilder(trimmed);
            blockIsItem = false;
        }

        EndRelease();
        return new ChangelogDocument(releases);
    }

    /// <summary>Splits a line into text, <c>`code`</c>, <c>**strong**</c> and http(s) links; unmatched markers stay text.</summary>
    public static ChangelogText ParseInline(string text)
    {
        var parts = new List<ChangelogInline>();
        var plain = new StringBuilder();

        void Flush()
        {
            if (plain.Length > 0)
            {
                parts.Add(new ChangelogInline(ChangelogInlineKind.Text, plain.ToString()));
                plain.Clear();
            }
        }

        var i = 0;
        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    parts.Add(new ChangelogInline(ChangelogInlineKind.Code, text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }
            else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    parts.Add(new ChangelogInline(ChangelogInlineKind.Strong, text[(i + 2)..end]));
                    i = end + 2;
                    continue;
                }
            }
            else if (text[i] == '[')
            {
                var match = InlineLink().Match(text, i);
                if (match.Success && match.Index == i)
                {
                    var label = match.Groups["text"].Value;
                    Flush();
                    parts.Add(Uri.TryCreate(match.Groups["url"].Value, UriKind.Absolute, out var url)
                              && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)
                        ? new ChangelogInline(ChangelogInlineKind.Link, label, url)
                        : new ChangelogInline(ChangelogInlineKind.Text, label));
                    i += match.Length;
                    continue;
                }
            }

            plain.Append(text[i]);
            i++;
        }

        Flush();
        return new ChangelogText(parts);
    }

    [GeneratedRegex(@"^\[[^\]]+\]:\s*\S")]
    private static partial Regex LinkReference();

    [GeneratedRegex(@"\[(?<text>[^\]]+)\]\((?<url>[^)\s]+)\)")]
    private static partial Regex InlineLink();

    [GeneratedRegex(@"^\[?(?<version>[^\]\s]+)\]?(?:\s+-\s+(?<date>\d{4}-\d{2}-\d{2}))?")]
    private static partial Regex ReleaseHeading();

    private sealed class GroupBuilder(string name)
    {
        public List<ChangelogText> Items { get; } = [];

        public ChangelogGroup Build() => new(name, Items);
    }

    private sealed class ReleaseBuilder(string? version, DateOnly? date)
    {
        public List<ChangelogText> Notes { get; } = [];

        public List<GroupBuilder> Groups { get; } = [];

        public static ReleaseBuilder FromHeading(string heading)
        {
            var match = ReleaseHeading().Match(heading);
            var version = match.Success ? match.Groups["version"].Value : heading;
            DateOnly? date = match.Success && DateOnly.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            return new ReleaseBuilder(
                string.Equals(version, UnreleasedName, StringComparison.OrdinalIgnoreCase) ? null : version, date);
        }

        public ChangelogRelease Build() => new(version, date, Notes, Groups.Select(g => g.Build()).ToList());
    }
}
