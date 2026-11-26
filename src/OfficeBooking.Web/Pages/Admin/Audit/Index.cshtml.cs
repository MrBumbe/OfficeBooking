using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Audit;

/// <summary>
/// Audit log viewer (T19, ADR-039): filters as GET query, server-side paging, newest first. Global Admins and Site Admins
/// (folder policy + service scope: Site Admins see only entries of their sites). <c>?type=Desk&amp;id=…</c> is the history
/// of one entity – linked from the desk, location and occupancy pages.
/// </summary>
public class IndexModel(IAuditQueries queries, IAccessScope scope) : PageModel
{
    /// <summary>Value of the site filter for "entries without a site" (Global Admin).</summary>
    public const string NoSiteValue = "none";

    [BindProperty(SupportsGet = true, Name = "type")]
    public string? EntityType { get; set; }

    [BindProperty(SupportsGet = true, Name = "id")]
    public string? EntityId { get; set; }

    [BindProperty(SupportsGet = true, Name = "user")]
    public string? UserFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public DateOnly? To { get; set; }

    [BindProperty(SupportsGet = true, Name = "act")]
    public string? ActionFilter { get; set; }

    /// <summary>Site id, <see cref="NoSiteValue"/> or empty (all visible sites).</summary>
    [BindProperty(SupportsGet = true, Name = "site")]
    public string? Site { get; set; }

    [BindProperty(SupportsGet = true, Name = "cid")]
    public string? CorrelationId { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    public bool IsGlobalAdmin => scope.IsGlobalAdmin;

    public IReadOnlyList<SiteOption> Sites { get; private set; } = [];

    public PagedResult<AuditListItem> Result { get; private set; } = new([], 1, AuditQueries.PageSize, 0);

    /// <summary>At least one filter is set (changes the empty-state text).</summary>
    public bool IsFiltered { get; private set; }

    /// <summary>The list shows the history of one entity (<c>id</c> filter set).</summary>
    public bool IsEntityHistory => !string.IsNullOrWhiteSpace(EntityId);

    /// <summary>Readable name of the entity whose history is shown (from the newest entry).</summary>
    public string? HistoryLabel { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            // Unparsable dates: drop them instead of failing the page.
            if (ModelState["from"]?.Errors.Count > 0)
            {
                From = null;
            }

            if (ModelState["to"]?.Errors.Count > 0)
            {
                To = null;
            }

            ModelState.Clear();
        }

        EntityType = AuditEntityTypes.Normalize(EntityType);
        ActionFilter = AuditActionNames.Normalize(ActionFilter);
        var siteId = Guid.TryParse(Site, out var parsed) ? parsed : (Guid?)null;
        var withoutSite = string.Equals(Site, NoSiteValue, StringComparison.OrdinalIgnoreCase) && scope.IsGlobalAdmin;
        if (siteId is null && !withoutSite)
        {
            Site = null;
        }

        var search = new AuditSearch(EntityType, EntityId, UserFilter, From, To, ActionFilter, siteId, withoutSite, CorrelationId, PageNumber);
        IsFiltered = EntityType is not null || !string.IsNullOrWhiteSpace(EntityId) || !string.IsNullOrWhiteSpace(UserFilter)
                     || From is not null || To is not null || ActionFilter is not null || Site is not null
                     || !string.IsNullOrWhiteSpace(CorrelationId);

        var result = await queries.SearchAsync(search, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Sites = await queries.ListFilterSitesAsync(cancellationToken);
        if (result.Outcome == AdminOutcome.Invalid)
        {
            foreach (var message in result.Errors.Values)
            {
                ModelState.AddModelError("to", message);
            }

            return Page();
        }

        Result = result.Value!;
        if (IsEntityHistory && Result.Items.Count > 0)
        {
            var newest = Result.Items[0];
            HistoryLabel = $"{AuditDisplay.EntityTypeLabel(newest.EntityType)} {AuditDisplay.EntityLabel(newest.EntityLabel, newest.EntityId)}";
        }

        return Page();
    }

    /// <summary>Route values of the current filter, for paging links.</summary>
    public Dictionary<string, string> RouteValues(int? page = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Add("type", EntityType);
        Add("id", EntityId);
        Add("user", UserFilter);
        Add("from", From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("to", To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add("act", ActionFilter);
        Add("site", Site);
        Add("cid", CorrelationId);
        if (page is > 1)
        {
            values["p"] = page.Value.ToString(CultureInfo.InvariantCulture);
        }

        return values;

        void Add(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                values[key] = value.Trim();
            }
        }
    }
}
