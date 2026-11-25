using System.ComponentModel.DataAnnotations;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Common.TimeZones;
using OfficeBooking.Domain.Locations;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>Site create/edit form. DataAnnotations give quick feedback; the domain is the authority (server side).</summary>
public sealed class SiteForm
{
    [Required]
    [StringLength(Site.NameMaxLength)]
    public string? Name { get; set; }

    [Required]
    [StringLength(Site.CodeMaxLength)]
    [RegularExpression(@"^\S+$", ErrorMessage = "The code must not contain spaces.")]
    public string? Code { get; set; }

    [Required(ErrorMessage = "Select a time zone.")]
    [Display(Name = "Time zone")]
    public string? TimeZoneId { get; set; }

    [StringLength(Site.AddressMaxLength)]
    public string? Address { get; set; }

    public SiteInput ToInput() => new(Name, Code, TimeZoneId, Address);
}

/// <summary>Building create/edit form.</summary>
public sealed class BuildingForm
{
    [Required]
    [StringLength(Building.NameMaxLength)]
    public string? Name { get; set; }

    [Display(Name = "Sort order")]
    [Range(LocationSortOrder.Min, LocationSortOrder.Max)]
    public int SortOrder { get; set; }

    public BuildingInput ToInput() => new(Name, SortOrder);
}

/// <summary>View model for the <c>_SiteFields</c> partial's time zone picker.</summary>
public static class TimeZonePicker
{
    public const string ViewDataKey = "ob.timezones";

    /// <summary>
    /// Picker options; an unknown <paramref name="current"/> value (e.g. a zone removed from the OS database) is kept
    /// as an extra option so editing a site never silently changes its zone.
    /// </summary>
    public static IReadOnlyList<TimeZoneOption> Options(ITimeZoneCatalog catalog, DateTimeOffset now, string? current)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var options = catalog.List(now);
        if (!string.IsNullOrEmpty(current) && !options.Any(o => o.Id == current))
        {
            options = [new TimeZoneOption(current, TimeSpan.Zero), .. options];
        }

        return options;
    }

    /// <summary>Server's own zone as an IANA id – a sensible default for a new site.</summary>
    public static string? ServerDefault()
    {
        var local = TimeZoneInfo.Local;
        if (local.HasIanaId)
        {
            return local.Id;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, System.Globalization.RegionInfo.CurrentRegion.TwoLetterISORegionName, out var regional))
        {
            return regional;
        }

        return TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out var iana) ? iana : null;
    }
}
