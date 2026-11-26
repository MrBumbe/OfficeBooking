using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Logs;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Logs;

/// <summary>One log entry with exception, stack trace, properties and the other entries of the same request (T18).</summary>
public class DetailsModel(ISystemLogQueries queries) : PageModel
{
    /// <summary>Query string of the list the user came from (only "?..." is accepted – stays on the list page).</summary>
    [BindProperty(SupportsGet = true, Name = "back")]
    public string? Back { get; set; }

    public SystemLogDetails Entry { get; private set; } = null!;

    /// <summary>Link back to the list, keeping its filters.</summary>
    public string BackUrl => (Url.Page("Index") ?? "/Admin/Logs")
                             + (Back is { Length: > 1 } back && back[0] == '?' && back.Length <= 2048 ? back : string.Empty);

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
