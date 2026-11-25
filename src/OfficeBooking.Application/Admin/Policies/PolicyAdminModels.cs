using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Admin.Policies;

/// <summary>
/// Policy form values. Durations are whole minutes (empty = no limit). <see cref="AllowFullDay"/> etc. map to
/// <see cref="BookingModes"/>. Future settings (check-in, auto-release) are not edited here and keep their stored values.
/// </summary>
public sealed record PolicyInput(
    bool AllowFullDay,
    bool AllowHalfDay,
    bool AllowCustom,
    TimeOnly? WorkdayStart,
    TimeOnly? WorkdayEnd,
    TimeOnly? HalfDaySplit,
    int? MaxDaysAhead,
    int? MaxDurationMinutes,
    int? MaxActiveBookings,
    bool AllowWeekends,
    int? CancellationCutoffMinutes)
{
    /// <summary>Upper bound for the minute fields (30 days) – keeps the TimeSpan conversion safe; the domain checks the real limits.</summary>
    public const int MaxMinutes = 30 * 24 * 60;

    public static PolicyInput From(BookingPolicySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new(
            settings.AllowedModes.HasFlag(BookingModes.FullDay),
            settings.AllowedModes.HasFlag(BookingModes.HalfDay),
            settings.AllowedModes.HasFlag(BookingModes.Custom),
            settings.WorkdayStart,
            settings.WorkdayEnd,
            settings.HalfDaySplit,
            settings.MaxDaysAhead,
            ToMinutes(settings.MaxDuration),
            settings.MaxActiveBookingsPerUser,
            settings.AllowWeekends,
            ToMinutes(settings.CancellationCutoff));
    }

    private static int? ToMinutes(TimeSpan? value) => value is { } span ? (int)span.TotalMinutes : null;
}

/// <summary>A site on the policy overview with its effective policy.</summary>
public sealed record SitePolicyListItem(
    Guid SiteId,
    string SiteName,
    string SiteCode,
    bool IsActive,
    PolicySource Source,
    BookingPolicySettings Settings);

/// <summary>
/// Policy overview: the global default and every site in the user's scope. <c>GlobalSettings</c> are the saved global
/// default, or the built-in defaults when <c>GlobalIsSaved</c> is false.
/// </summary>
public sealed record PolicyOverview(
    BookingPolicySettings GlobalSettings,
    bool GlobalIsSaved,
    IReadOnlyList<SitePolicyListItem> Sites);

/// <summary>
/// Global default policy for the editor. <c>IsSaved</c> is false on a fresh installation (the form shows the built-in
/// defaults and saving creates the row); <c>RowVersion</c> is "" then. <c>SitesUsingGlobal</c> counts sites (active or
/// not) without their own policy.
/// </summary>
public sealed record GlobalPolicyDetails(
    BookingPolicySettings Settings,
    bool IsSaved,
    string RowVersion,
    int SitesUsingGlobal);

/// <summary>
/// A site's policy for the editor: <c>Settings</c> are the effective settings (the override, or the global default the
/// site inherits), <c>GlobalSettings</c> the global default for comparison, <c>RowVersion</c> the override's row version
/// ("" when the site has none) and <c>Preview</c> what the effective policy means today (<c>null</c> if the site's time
/// zone is unknown on this server).
/// </summary>
public sealed record SitePolicyDetails(
    Guid SiteId,
    string SiteName,
    string SiteCode,
    string TimeZoneId,
    bool SiteIsActive,
    PolicySource Source,
    BookingPolicySettings Settings,
    BookingPolicySettings GlobalSettings,
    string RowVersion,
    PolicyPreview? Preview)
{
    public bool HasOverride => Source == PolicySource.SiteOverride;
}
