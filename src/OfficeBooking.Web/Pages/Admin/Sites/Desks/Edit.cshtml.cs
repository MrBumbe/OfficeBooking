using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.Rendering;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Desks;

/// <summary>Edit a desk, incl. moving it to another area of the same site. Authorized against the desk's stored site.</summary>
public class EditModel(ILocationAdminService service, IEquipmentAdminService equipment) : PageModel
{
    [BindProperty]
    public DeskForm Input { get; set; } = new();

    [BindProperty]
    public string? RowVersion { get; set; }

    public Guid Id { get; private set; }

    public string DeskCode { get; private set; } = string.Empty;

    public bool IsActive { get; private set; }

    public LocationPath Path { get; private set; } = null!;

    public IReadOnlyList<SelectListItem> AreaOptions { get; private set; } = [];

    public bool IsConflict { get; private set; }

    public DeskEquipmentFields Equipment { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken) =>
        await LoadAsync(id, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAsync(Guid id, CancellationToken cancellationToken)
    {
        var (posted, postedVersion) = (Input, RowVersion);
        if (await LoadAsync(id, cancellationToken) is { } failure)
        {
            return failure;
        }

        (Input, RowVersion) = (posted, postedVersion);

        // Show what was posted; inactive tags the desk has stay listed even when unticked.
        var stored = Equipment.Selected;
        Equipment = Equipment with
        {
            Options = [.. Equipment.Options.Where(o => o.IsActive || stored.Contains(o.Id) || Input.EquipmentTagIds.Contains(o.Id))],
            Selected = [.. Input.EquipmentTagIds],
            AlwaysShown = stored,
        };
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.UpdateDeskAsync(id, Input.ToInput(), RowVersion, cancellationToken);
        if (this.ToHttpFailure(result) is { } updateFailure)
        {
            return updateFailure;
        }

        if (!result.Succeeded)
        {
            IsConflict = result.Outcome == AdminOutcome.Conflict;
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, "Desk saved.");
        return RedirectToPage("/Admin/Sites/Areas/Details", new { id = Input.AreaId });
    }

    private async Task<IActionResult?> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetDeskAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        var desk = result.Value!;
        Id = desk.Id;
        DeskCode = desk.Code;
        IsActive = desk.IsActive;
        Path = desk.Path;
        RowVersion = desk.RowVersion;
        Input = new DeskForm
        {
            Code = desk.Code,
            Name = desk.Name,
            AreaId = desk.Path.AreaId!.Value,
            IsBookable = desk.IsBookable,
            Note = desk.Note,
            EquipmentTagIds = [.. desk.EquipmentTagIds],
        };
        var options = await equipment.ListOptionsAsync(desk.Path.SiteId, cancellationToken);
        Equipment = new DeskEquipmentFields(desk.Path.SiteId, options.Value ?? [], desk.EquipmentTagIds);

        var areas = await service.ListAreaOptionsAsync(desk.Path.SiteId, cancellationToken);
        AreaOptions = [.. (areas.Value ?? []).Select(a => new SelectListItem(a.IsActive ? a.Label : $"{a.Label} (inactive)", a.Id.ToString()))];
        return null;
    }
}
