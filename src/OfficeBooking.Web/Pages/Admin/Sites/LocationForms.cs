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

    /// <summary>Privacy setting: everyone may see who booked a desk on this site (T17). New sites: on.</summary>
    [Display(Name = "Show who booked a desk")]
    public bool ShowBookedBy { get; set; } = true;

    /// <summary>Desk codes as text on floor plan markers (T17e). New sites: off.</summary>
    [Display(Name = "Show desk codes on floor plans")]
    public bool ShowDeskLabelsOnPlan { get; set; }

    /// <summary>Fill of desk shapes on floor plans (T17g). New sites: translucent.</summary>
    [Display(Name = "Desk shapes on floor plans")]
    public PlanDeskFill PlanDeskFill { get; set; } = PlanDeskFill.Translucent;

    public SiteInput ToInput() => new(Name, Code, TimeZoneId, Address, ShowBookedBy, ShowDeskLabelsOnPlan, PlanDeskFill);
}

/// <summary>Building create/edit form.</summary>
public sealed class LocationNameForm
{
    [Required]
    [StringLength(Building.NameMaxLength)]
    public string? Name { get; set; }

    [Display(Name = "Sort order")]
    [Range(LocationSortOrder.Min, LocationSortOrder.Max)]
    public int SortOrder { get; set; }

    public LocationNameInput ToInput() => new(Name, SortOrder);
}

/// <summary>Desk create/edit form. <see cref="AreaId"/> is only editable on the edit page (move within the site).</summary>
public sealed class DeskForm
{
    [Required]
    [StringLength(Desk.CodeMaxLength)]
    [RegularExpression(@"^\s*\S+\s*$", ErrorMessage = "The code must not contain spaces.")]
    public string? Code { get; set; }

    [StringLength(Desk.NameMaxLength)]
    public string? Name { get; set; }

    [Display(Name = "Area")]
    public Guid AreaId { get; set; }

    [Display(Name = "Bookable")]
    public bool IsBookable { get; set; } = true;

    /// <summary>Plain-text note shown in the booking dialog (T17f).</summary>
    [StringLength(Desk.NoteMaxLength)]
    public string? Note { get; set; }

    /// <summary>Ticked equipment tags (T17f). Unticked boxes are not posted, so an empty list removes all tags.</summary>
    [Display(Name = "Equipment")]
    public List<Guid> EquipmentTagIds { get; set; } = [];

    public DeskInput ToInput() => new(Code, Name, AreaId, IsBookable, Note, EquipmentTagIds);
}

/// <summary>Bulk-add desks form.</summary>
public sealed class DeskBulkForm
{
    [Required(ErrorMessage = "Enter a range of desk codes.")]
    [StringLength(2 * Desk.CodeMaxLength + 3)]
    [Display(Name = "Desk codes")]
    public string? Range { get; set; }

    [Display(Name = "Bookable")]
    public bool IsBookable { get; set; } = true;

    public DeskBulkInput ToInput() => new(Range, IsBookable);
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
