using System.Globalization;

namespace OfficeBooking.Application.Common.TimeZones;

/// <summary>A selectable IANA time zone with its current UTC offset (for pickers).</summary>
public sealed record TimeZoneOption(string Id, TimeSpan CurrentOffset)
{
    /// <summary>Region part of the id (<c>Europe</c> for <c>Europe/Stockholm</c>; <c>Other</c> without a slash).</summary>
    public string Group => Id.Contains('/', StringComparison.Ordinal) ? Id[..Id.IndexOf('/', StringComparison.Ordinal)] : "Other";

    /// <summary>E.g. <c>(UTC+01:00) Europe/Stockholm</c>.</summary>
    public string Label
    {
        get
        {
            var sign = CurrentOffset < TimeSpan.Zero ? "-" : "+";
            return string.Create(CultureInfo.InvariantCulture, $"(UTC{sign}{CurrentOffset.Duration():hh\\:mm}) {Id.Replace('_', ' ')}");
        }
    }
}

/// <summary>IANA time zone ids known to this server, for the site time zone picker.</summary>
public interface ITimeZoneCatalog
{
    /// <summary>All zones, ordered by region and id. Offsets are computed for <paramref name="at"/>.</summary>
    IReadOnlyList<TimeZoneOption> List(DateTimeOffset at);
}

/// <summary>
/// Builds the list from the OS time zone database. Linux reports IANA ids directly; Windows reports Windows ids, which
/// are mapped to IANA ids per region (ICU) so city zones such as <c>Europe/Stockholm</c> are offered, not only the
/// primary zone of each Windows id (<c>Europe/Berlin</c>).
/// </summary>
public sealed class TimeZoneCatalog : ITimeZoneCatalog
{
    private static readonly Lazy<IReadOnlyList<string>> Ids = new(LoadIds);

    public IReadOnlyList<TimeZoneOption> List(DateTimeOffset at)
    {
        var options = new List<TimeZoneOption>(Ids.Value.Count);
        foreach (var id in Ids.Value)
        {
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone))
            {
                options.Add(new TimeZoneOption(id, zone.GetUtcOffset(at)));
            }
        }

        return options;
    }

    /// <summary>Whether <paramref name="id"/> is offered by the picker.</summary>
    public static bool Contains(string id) => Ids.Value.Contains(id, StringComparer.Ordinal);

    private static List<string> LoadIds()
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var regions = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
            .Select(c => TryRegion(c.Name))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var zone in TimeZoneInfo.GetSystemTimeZones())
        {
            if (zone.HasIanaId)
            {
                ids.Add(zone.Id);
                continue;
            }

            if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var primary))
            {
                ids.Add(primary);
            }

            foreach (var region in regions)
            {
                if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, region, out var iana))
                {
                    ids.Add(iana);
                }
            }
        }

        // Keep only ids the domain accepts (Site.TimeZoneId must resolve to a zone with an IANA id).
        return [.. ids
            .Where(id => id.Contains('/', StringComparison.Ordinal) || id == "UTC")
            .Where(id => TimeZoneInfo.TryFindSystemTimeZoneById(id, out var z) && z.HasIanaId)
            .Order(StringComparer.Ordinal)];
    }

    private static string? TryRegion(string cultureName)
    {
        try
        {
            var name = new RegionInfo(cultureName).TwoLetterISORegionName;
            return name.Length == 2 ? name : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
