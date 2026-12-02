using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Locations;

/// <summary>A physical location (campus/office) with its own time zone. Root of the location hierarchy.</summary>
public sealed class Site : SoftDeletableEntity, IAudited
{
    public const int NameMaxLength = 100;
    public const int CodeMaxLength = 20;
    public const int TimeZoneIdMaxLength = 64;
    public const int AddressMaxLength = 300;
    public const int ExternalIdMaxLength = 100;

    private Site()
    {
        Name = null!;
        Code = null!;
        TimeZoneId = null!;
    }

    public string Name { get; private set; }

    /// <summary>Short code, unique across sites, stored upper case (e.g. <c>ALPHA</c>).</summary>
    public string Code { get; private set; }

    /// <summary>IANA time zone id (e.g. <c>Europe/Stockholm</c>). All local booking times are interpreted in this zone.</summary>
    public string TimeZoneId { get; private set; }

    public string? Address { get; private set; }

    /// <summary>Identifier in an external system (future integrations).</summary>
    public string? ExternalId { get; private set; }

    /// <summary>
    /// Privacy setting (T17): whether every signed-in user may see <em>who</em> booked a desk on this site (occupancy view
    /// and booking grid). When off, regular users only see that a desk is taken; their own bookings and the site's
    /// admins/managers always see names. Default: on.
    /// </summary>
    public bool ShowBookedBy { get; private set; } = true;

    /// <summary>
    /// Whether floor plan markers show the desk code as text (T17e). Default: off – codes are rarely relevant on the plan;
    /// they stay in the marker's tooltip, accessible name and the booking dialog. The plan editor always shows them.
    /// </summary>
    public bool ShowDeskLabelsOnPlan { get; private set; }

    /// <summary>
    /// How desk shapes on floor plans are filled with their status colour (T17g): translucent (the drawing shows through,
    /// default) or solid.
    /// </summary>
    public PlanDeskFill PlanDeskFill { get; private set; } = PlanDeskFill.Translucent;

    /// <summary>
    /// The public holiday calendar the site follows (T33, ADR-063); <c>null</c> = no holidays (only the site's own closure
    /// days). Chosen by the site's Site Admin; the calendars are managed by Global Admins.
    /// </summary>
    public Guid? HolidayCalendarId { get; private set; }

    public static Site Create(string name, string code, string timeZoneId, string? address = null, string? externalId = null)
    {
        var site = new Site();
        site.Update(name, code, timeZoneId, address);
        site.ExternalId = Guard.Optional(externalId, nameof(ExternalId), ExternalIdMaxLength);
        return site;
    }

    public void Update(string name, string code, string timeZoneId, string? address)
    {
        Name = Guard.Required(name, nameof(Name), NameMaxLength);
        Code = LocationCode.Normalize(code, nameof(Code), CodeMaxLength);
        TimeZoneId = ValidateTimeZone(timeZoneId);
        Address = Guard.Optional(address, nameof(Address), AddressMaxLength);
    }

    /// <summary>Sets the privacy setting <see cref="ShowBookedBy"/>.</summary>
    public void SetShowBookedBy(bool show) => ShowBookedBy = show;

    /// <summary>Sets <see cref="ShowDeskLabelsOnPlan"/>.</summary>
    public void SetShowDeskLabelsOnPlan(bool show) => ShowDeskLabelsOnPlan = show;

    /// <summary>Sets <see cref="PlanDeskFill"/>.</summary>
    public void SetPlanDeskFill(PlanDeskFill fill) => PlanDeskFill = Enum.IsDefined(fill)
        ? fill
        : throw new DomainValidationException("PlanDeskFill.Invalid", "Choose how desk shapes are filled on floor plans.");

    /// <summary>Links the site to a holiday calendar (<c>null</c> = none).</summary>
    public void SetHolidayCalendar(Guid? calendarId) =>
        HolidayCalendarId = calendarId == Guid.Empty ? null : calendarId;

    /// <summary>Resolves <see cref="TimeZoneId"/> to a <see cref="TimeZoneInfo"/>.</summary>
    public TimeZoneInfo GetTimeZone() => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    private static string ValidateTimeZone(string? timeZoneId)
    {
        var id = Guard.Required(timeZoneId, nameof(TimeZoneId), TimeZoneIdMaxLength);
        if (!TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) || !zone.HasIanaId)
        {
            throw new DomainValidationException(
                "TimeZoneId.Invalid", $"'{id}' is not a known IANA time zone id (e.g. Europe/Stockholm).");
        }

        return id;
    }
}
