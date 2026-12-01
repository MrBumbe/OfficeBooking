using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Reports;

/// <summary>
/// A user's opt-in to the monthly report e-mail of one site (T30, ADR-056). The e-mail holds only a link to the report
/// page; whether the user may still open the report is checked when the e-mail is sent and again when the link is
/// opened. Unsubscribing deletes the row (audited).
/// </summary>
public sealed class ReportSubscription : AuditableEntity, IAudited
{
    private ReportSubscription()
    {
    }

    public Guid UserId { get; private set; }

    public Guid SiteId { get; private set; }

    public static ReportSubscription Create(Guid userId, Guid siteId) => new()
    {
        UserId = Guard.NotEmpty(userId, nameof(UserId)),
        SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
    };
}
