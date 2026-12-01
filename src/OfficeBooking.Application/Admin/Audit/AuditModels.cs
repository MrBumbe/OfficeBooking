using System.Text;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Application.Admin.Audit;

/// <summary>
/// Audit log filter (T19). All criteria are optional and combined with AND; <paramref name="Page"/> is 1-based and
/// clamped to the available pages. Dates are UTC calendar days (inclusive).
/// </summary>
/// <remarks>
/// <para><c>EntityType</c>: One of <see cref="AuditEntityTypes.All"/> (case-insensitive). Unknown = all.</para>
/// <para><c>EntityId</c>: Exact entity id – the history of one desk, booking, site, …</para>
/// <para><c>User</c>: Part of the acting user's <c>DOMAIN\name</c> (case-insensitive).</para>
/// <para><c>Action</c>: One of <see cref="AuditActionNames.All"/> (case-insensitive). Unknown = all.</para>
/// <para><c>SiteId</c> / <c>WithoutSite</c>: Entries of one site, or entries without a site (Global Admin only).</para>
/// <para><c>CorrelationId</c>: Exact correlation id – all changes of one request.</para>
/// </remarks>
public sealed record AuditSearch(
    string? EntityType = null,
    string? EntityId = null,
    string? User = null,
    DateOnly? From = null,
    DateOnly? To = null,
    string? Action = null,
    Guid? SiteId = null,
    bool WithoutSite = false,
    string? CorrelationId = null,
    int Page = 1);

/// <summary>Entity types that are audited: every <see cref="IAudited"/> class of the domain (no hardcoded list).</summary>
public static class AuditEntityTypes
{
    /// <summary>
    /// Pseudo entity type of monthly reports (T29, ADR-055): <c>entity_id</c> is the site id, action
    /// <see cref="AuditActions.ReportViewed"/> or <see cref="AuditActions.ReportExported"/>.
    /// </summary>
    public const string Report = "Report";

    /// <summary>CLR names as stored in <c>audit_entries.entity_type</c> plus <see cref="Report"/>, alphabetical.</summary>
    public static readonly IReadOnlyList<string> All = [.. typeof(IAudited).Assembly.GetTypes()
        .Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IAudited).IsAssignableFrom(t))
        .Select(t => t.Name)
        .Append(Report)
        .Order(StringComparer.Ordinal)];

    /// <summary>The canonical spelling of <paramref name="entityType"/>, or <c>null</c> when unknown.</summary>
    public static string? Normalize(string? entityType) =>
        All.FirstOrDefault(t => string.Equals(t, entityType?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"FloorPlanDesk" → "Floor plan desk".</summary>
    public static string DisplayName(string entityType) => Humanize(entityType);

    internal static string Humanize(string pascalCase)
    {
        ArgumentNullException.ThrowIfNull(pascalCase);
        var builder = new StringBuilder(pascalCase.Length + 8);
        for (var i = 0; i < pascalCase.Length; i++)
        {
            var c = pascalCase[i];
            if (i > 0 && char.IsUpper(c))
            {
                builder.Append(' ').Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}

/// <summary>Action names that can appear in <c>audit_entries.action</c> (<see cref="AuditActions"/>).</summary>
public static class AuditActionNames
{
    public static readonly IReadOnlyList<string> All =
    [
        AuditActions.Created,
        AuditActions.Modified,
        AuditActions.Deleted,
        AuditActions.Deactivated,
        AuditActions.Reactivated,
        AuditActions.BookingCancelled,
        AuditActions.BookingRescheduled,
        AuditActions.GuestAnonymized,
        AuditActions.ReportExported,
        AuditActions.ReportViewed,
    ];

    /// <summary>The canonical spelling of <paramref name="action"/>, or <c>null</c> when unknown.</summary>
    public static string? Normalize(string? action) =>
        All.FirstOrDefault(a => string.Equals(a, action?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>"BookingCancelled" → "Booking cancelled".</summary>
    public static string DisplayName(string action) => AuditEntityTypes.Humanize(action);
}

/// <summary>A row of the audit list.</summary>
/// <remarks>
/// <para><c>EntityLabel</c>: Readable name of the entity (desk code, site name, …) when it can be found – current name
/// from the database, else a name stored in the entry's values (deleted entities); <c>null</c> otherwise.</para>
/// <para><c>ChangedProperties</c>: Property names in the entry (for updates: the changed ones).</para>
/// </remarks>
public sealed record AuditListItem(
    long Id,
    DateTimeOffset Timestamp,
    string Username,
    string EntityType,
    string EntityId,
    string? EntityLabel,
    string Action,
    Guid? SiteId,
    string? SiteName,
    IReadOnlyList<string> ChangedProperties,
    string? CorrelationId);

/// <summary>One property of an audit entry: value before and after (raw JSON text for non-strings).</summary>
/// <param name="Property">CLR property name.</param>
/// <param name="HasOld">The entry records a previous value (absent for created entities).</param>
/// <param name="OldValue">Previous value; <c>null</c> = JSON null (when <paramref name="HasOld"/>).</param>
/// <param name="HasNew">The entry records a new value (absent for deleted entities).</param>
/// <param name="NewValue">New value; <c>null</c> = JSON null (when <paramref name="HasNew"/>).</param>
public sealed record AuditValueChange(string Property, bool HasOld, string? OldValue, bool HasNew, string? NewValue)
{
    /// <summary>Both values are recorded and differ (an update).</summary>
    public bool IsChanged => HasOld && HasNew && !string.Equals(OldValue, NewValue, StringComparison.Ordinal);
}

/// <summary>Everything about one audit entry, plus the other changes of the same request (visible to the viewer).</summary>
/// <remarks>
/// <para><c>Changes</c>: Old/new value per property, in the order the entry stores them.</para>
/// <para><c>Related</c>: Entries with the same correlation id in the viewer's scope, oldest first (at most
/// <see cref="AuditQueries.RelatedLimit"/>), including this one.</para>
/// </remarks>
public sealed record AuditDetails(
    long Id,
    DateTimeOffset Timestamp,
    string Username,
    Guid? UserId,
    string EntityType,
    string EntityId,
    string? EntityLabel,
    string Action,
    Guid? SiteId,
    string? SiteName,
    string? CorrelationId,
    IReadOnlyList<AuditValueChange> Changes,
    IReadOnlyList<AuditListItem> Related,
    int RelatedTotal);
