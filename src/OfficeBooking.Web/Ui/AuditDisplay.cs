using System.Globalization;
using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Domain.Auditing;

namespace OfficeBooking.Web.Ui;

/// <summary>Formatting for the audit log viewer (T19). Times are UTC like the System Logs portal (ADR-037, ADR-039).</summary>
public static class AuditDisplay
{
    /// <summary>Longest value shown in full in the diff table; longer values are shortened with a "…".</summary>
    public const int MaxValueLength = 2000;

    /// <summary>CSS class of the action badge (<c>ob-level</c> shape, <c>ob-action-*</c> colour in site.css).</summary>
    public static string ActionClass(string action) => "ob-level " + action switch
    {
        AuditActions.Created => "ob-action-created",
        AuditActions.Deleted => "ob-action-deleted",
        AuditActions.Deactivated => "ob-action-deactivated",
        AuditActions.Reactivated => "ob-action-reactivated",
        AuditActions.BookingCancelled => "ob-action-cancelled",
        _ => "ob-action-modified",
    };

    public static string ActionLabel(string action) => AuditActionNames.DisplayName(action);

    public static string EntityTypeLabel(string entityType) => AuditEntityTypes.DisplayName(entityType);

    /// <summary>The entity's readable name, else its id shortened to 8 characters (full id in the title).</summary>
    public static string EntityLabel(string? label, string entityId) =>
        !string.IsNullOrWhiteSpace(label) ? label : entityId.Length > 8 && Guid.TryParse(entityId, out _) ? entityId[..8] + "…" : entityId;

    /// <summary>
    /// One recorded value: <c>null</c> for JSON null, ISO timestamps as "yyyy-MM-dd HH:mm:ss UTC", very long values
    /// shortened. Everything else as stored (strings unquoted, numbers/booleans/objects as JSON).
    /// </summary>
    public static string FormatValue(string? value)
    {
        if (value is null)
        {
            return "null";
        }

        if (value.Length is >= 19 and <= 40 && value[10] == 'T'
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var timestamp)
            && HasOffset(value))
        {
            return timestamp.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        }

        return value.Length > MaxValueLength ? value[..MaxValueLength] + "…" : value;
    }

    /// <summary>"2026-11-30T07:00:00+00:00" / "…Z" carry an offset; "2026-11-30T07:00:00" (local) is shown as stored.</summary>
    private static bool HasOffset(string value) =>
        value.EndsWith('Z') || (value.Length > 6 && value[^6] is '+' or '-' && value[^3] == ':');

    /// <summary>"Code, Name" – at most <paramref name="max"/> names, then "+N".</summary>
    public static string PropertySummary(IReadOnlyList<string> properties, int max = 4)
    {
        ArgumentNullException.ThrowIfNull(properties);
        if (properties.Count <= max)
        {
            return string.Join(", ", properties);
        }

        return string.Join(", ", properties.Take(max)) + " +" + (properties.Count - max).ToString(CultureInfo.InvariantCulture);
    }
}

/// <summary>
/// Model of the <c>_AuditHistoryLink</c> partial: a "History" link to the audit viewer for one entity. Rendered only for
/// Global Admins and Site Admins of <paramref name="SiteId"/> (the viewer checks again against the stored entries).
/// </summary>
/// <param name="EntityType">CLR name as stored in <c>audit_entries.entity_type</c>, e.g. <c>Desk</c>.</param>
/// <param name="EntityId">Entity id.</param>
/// <param name="SiteId">Site of the entity (loaded from the database by the page).</param>
/// <param name="Compact">Icon-only small link (desk tiles) instead of a button.</param>
public sealed record AuditHistoryLink(string EntityType, Guid EntityId, Guid SiteId, bool Compact = false);
