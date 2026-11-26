using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Logs;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Logs;

/// <summary>
/// System Logs portal (T18, ADR-037): filters as GET query, server-side paging, newest first. Global Admins and Site Admins
/// (folder policy + service scope: Site Admins see only entries of their sites).
/// </summary>
public class IndexModel(ISystemLogQueries queries, IAccessScope scope) : PageModel
{
    /// <summary>Value of the site filter for "entries without a site" (Global Admin).</summary>
    public const string NoSiteValue = "none";

    [BindProperty(SupportsGet = true, Name = "user")]
    public string? UserFilter { get; set; }

    [BindProperty(SupportsGet = true, Name = "from")]
    public DateOnly? From { get; set; }

    [BindProperty(SupportsGet = true, Name = "to")]
    public DateOnly? To { get; set; }

    [BindProperty(SupportsGet = true, Name = "level")]
    public string? Level { get; set; }

    /// <summary>Site id, <see cref="NoSiteValue"/> or empty (all visible sites).</summary>
    [BindProperty(SupportsGet = true, Name = "site")]
    public string? Site { get; set; }

    [BindProperty(SupportsGet = true, Name = "module")]
    public string? Module { get; set; }

    [BindProperty(SupportsGet = true, Name = "q")]
    public string? Text { get; set; }

    [BindProperty(SupportsGet = true, Name = "cid")]
    public string? CorrelationId { get; set; }

    [BindProperty(SupportsGet = true, Name = "p")]
    public int PageNumber { get; set; } = 1;

    public bool IsGlobalAdmin => scope.IsGlobalAdmin;

    public IReadOnlyList<SiteOption> Sites { get; private set; } = [];

    public PagedResult<SystemLogListItem> Result { get; private set; } = new([], 1, SystemLogQueries.PageSize, 0);

    /// <summary>At least one filter is set (changes the empty-state text).</summary>
    public bool IsFiltered { get; private set; }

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

        Level = SystemLogLevels.Normalize(Level);
        var siteId = Guid.TryParse(Site, out var parsed) ? parsed : (Guid?)null;
        var withoutSite = string.Equals(Site, NoSiteValue, StringComparison.OrdinalIgnoreCase) && scope.IsGlobalAdmin;
        if (siteId is null && !withoutSite)
        {
            Site = null;
        }

        var search = new SystemLogSearch(UserFilter, From, To, Level, siteId, withoutSite, Module, Text, CorrelationId, PageNumber);
        IsFiltered = !string.IsNullOrWhiteSpace(UserFilter) || From is not null || To is not null || Level is not null
                     || Site is not null || !string.IsNullOrWhiteSpace(Module) || !string.IsNullOrWhiteSpace(Text)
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
        return Page();
    }

    /// <summary>Route values of the current filter, for paging and filter links.</summary>
    public Dictionary<string, string> RouteValues(int? page = null, string? correlationId = null)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        Add("user", UserFilter);
        Add("from", From?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Add("to", To?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        Add("level", Level);
        Add("site", Site);
        Add("module", Module);
        Add("q", Text);
        Add("cid", correlationId ?? CorrelationId);
        if (page is > 1)
        {
            values["p"] = page.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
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
