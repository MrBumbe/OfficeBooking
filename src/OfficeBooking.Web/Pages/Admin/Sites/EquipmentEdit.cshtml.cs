using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>Rename / reorder an equipment tag (T17f). Authorized against the tag's stored site.</summary>
public class EquipmentEditModel(IEquipmentAdminService service) : PageModel
{
    [BindProperty]
    public EquipmentTagForm Input { get; set; } = new();

    [BindProperty]
    public string? RowVersion { get; set; }

    public EquipmentTagDetails Tag { get; private set; } = null!;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is { } failure)
        {
            return failure;
        }

        Input = new EquipmentTagForm { Name = Tag.Name, SortOrder = Tag.SortOrder };
        RowVersion = Tag.RowVersion;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await LoadAsync(id, cancellationToken) is { } failure)
        {
            return failure;
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.UpdateTagAsync(id, Input.ToInput(), RowVersion, cancellationToken);
        if (this.Completed(result, "Equipment tag saved.", () => RedirectToPage("Equipment", new { siteId = Tag.SiteId })) is { } done)
        {
            return done;
        }

        IsConflict = result.Outcome == AdminOutcome.Conflict;
        ModelState.AddErrors(result);
        return Page();
    }

    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetTagAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Tag = result.Value!;
        return null;
    }
}
