using System.Globalization;
using System.Text.RegularExpressions;

namespace OfficeBooking.Application.Admin.Locations;

/// <summary>
/// Expands a desk code range for bulk-add: <c>A01-A20</c> → A01 … A20. The prefix may be repeated after the dash or
/// left out (<c>A01-20</c>); en/em dashes are accepted. Numbers are zero-padded to the width of the first number
/// (<c>A1-A12</c> → A1 … A12, <c>A001-A012</c> → A001 … A012). Codes are returned upper case; the domain validates them.
/// </summary>
public static partial class DeskCodeRange
{
    /// <summary>Maximum number of desks created by one bulk-add.</summary>
    public const int MaxCount = 100;

    public const string Example = "A01-A20";

    public static bool TryExpand(string? range, out IReadOnlyList<string> codes, out string error)
    {
        codes = [];
        var match = RangePattern().Match(range?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            error = $"Enter a range like {Example} (prefix, first number, dash, last number).";
            return false;
        }

        var prefix = match.Groups["prefix"].Value.ToUpperInvariant();
        var first = match.Groups["first"].Value;
        if (first.Length > 6 || match.Groups["last"].Value.Length > 6)
        {
            error = "Desk numbers may have at most 6 digits.";
            return false;
        }

        var start = int.Parse(first, CultureInfo.InvariantCulture);
        var end = int.Parse(match.Groups["last"].Value, CultureInfo.InvariantCulture);
        if (end < start)
        {
            error = "The last number must not be lower than the first.";
            return false;
        }

        if (end - start + 1 > MaxCount)
        {
            error = $"At most {MaxCount} desks can be added at once.";
            return false;
        }

        var format = "D" + first.Length.ToString(CultureInfo.InvariantCulture);
        codes = [.. Enumerable.Range(start, end - start + 1).Select(n => prefix + n.ToString(format, CultureInfo.InvariantCulture))];
        error = string.Empty;
        return true;
    }

    // Lazy prefix + digits, a dash (-, en dash, em dash), optionally the same prefix again, digits.
    [GeneratedRegex(@"^(?<prefix>\S*?)(?<first>\d+)\s*[-–—]\s*(?:\k<prefix>)?(?<last>\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex RangePattern();
}
