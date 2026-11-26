using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>
/// The equipment tags of a site (T17f, ADR-041): add, rename, reorder, deactivate/reactivate, delete unused tags.
/// Global Admins, Site Admins and Site Managers of the site (folder policy + service check on the site from the database).
/// </summary>
public class EquipmentModel(IEquipmentAdminService service) : PageModel
{
    public SiteEquipment Equipment { get; private set; } = null!;

    [BindProperty]
    public EquipmentTagForm Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid siteId, CancellationToken cancellationToken) =>
        await LoadAsync(siteId, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAsync(Guid siteId, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return await LoadAsync(siteId, cancellationToken) ?? Page();
        }

        var result = await service.CreateTagAsync(siteId, Input.ToInput(), cancellationToken);
        if (this.Completed(result, $"Equipment tag \"{Input.Name?.Trim()}\" added.", () => RedirectToPage("Equipment", new { siteId })) is { } done)
        {
            return done;
        }

        ModelState.AddErrors(result);
        return await LoadAsync(siteId, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostDeactivateAsync(Guid siteId, Guid tagId, CancellationToken cancellationToken) =>
        this.Toast(await service.SetTagActiveAsync(tagId, false, cancellationToken), "Equipment tag deactivated.", () => RedirectToPage("Equipment", new { siteId }));

    public async Task<IActionResult> OnPostReactivateAsync(Guid siteId, Guid tagId, CancellationToken cancellationToken) =>
        this.Toast(await service.SetTagActiveAsync(tagId, true, cancellationToken), "Equipment tag reactivated.", () => RedirectToPage("Equipment", new { siteId }));

    public async Task<IActionResult> OnPostDeleteAsync(Guid siteId, Guid tagId, CancellationToken cancellationToken) =>
        this.Toast(await service.DeleteTagAsync(tagId, cancellationToken), "Equipment tag deleted.", () => RedirectToPage("Equipment", new { siteId }));

    private async Task<IActionResult?> LoadAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var result = await service.ListTagsAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Equipment = result.Value!;
        return null;
    }
}

/// <summary>Equipment tag create/edit form.</summary>
public sealed class EquipmentTagForm
{
    [Required]
    [StringLength(EquipmentTag.NameMaxLength)]
    public string? Name { get; set; }

    [Display(Name = "Sort order")]
    [Range(LocationSortOrder.Min, LocationSortOrder.Max)]
    public int SortOrder { get; set; }

    public EquipmentTagInput ToInput() => new(Name, SortOrder);
}
