using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Audit;

/// <summary>One audit entry: old/new values side by side and the other changes of the same request (T19).</summary>
public class DetailsModel(IAuditQueries queries) : PageModel
{
    /// <summary>Query string of the list the user came from (only "?..." is accepted – stays on the list page).</summary>
    [BindProperty(SupportsGet = true, Name = "back")]
    public string? Back { get; set; }

    public AuditDetails Entry { get; private set; } = null!;

    /// <summary>The list's query string when it is one ("?..."), else <c>null</c> – passed on to related entries.</summary>
    public string? ValidBack => Back is { Length: > 1 } back && back[0] == '?' && back.Length <= 2048 ? back : null;

    /// <summary>Link back to the list, keeping its filters.</summary>
    public string BackUrl => (Url.Page("Index") ?? "/Admin/Audit") + ValidBack;

    public async Task<IActionResult> OnGetAsync(long id, CancellationToken cancellationToken)
    {
        var result = await queries.GetAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Entry = result.Value!;
        return Page();
    }
}
