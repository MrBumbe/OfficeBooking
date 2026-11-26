using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites.Floors;

/// <summary>
/// Floor plan editor (T17b, ADR-038): upload/replace/remove the plan image; place desks and draw area rectangles
/// (floor-plan-editor.js) and save the whole layout at once. Authorization is done by the service against the floor's
/// site in the database.
/// </summary>
[RequestSizeLimit(UploadRequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = UploadRequestLimit)]
public class PlanModel(IFloorPlanAdminService service) : PageModel
{
    /// <summary>The image limit plus room for the multipart envelope and the other fields.</summary>
    public const long UploadRequestLimit = FloorPlan.MaxImageBytes + (512 * 1024);

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public FloorPlanEditor Editor { get; private set; } = null!;

    public async Task<IActionResult> OnGetAsync(Guid id, CancellationToken cancellationToken)
    {
        var result = await service.GetEditorAsync(id, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Editor = result.Value!;
        return Page();
    }

    public async Task<IActionResult> OnPostUploadAsync(Guid id, IFormFile? file, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "Choose an image file to upload.");
            return RedirectToPage(new { id, handler = (string?)null });
        }

        if (file.Length > FloorPlan.MaxImageBytes)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, $"The file is too large (max {FloorPlan.MaxImageBytes / (1024 * 1024)} MB).");
            return RedirectToPage(new { id, handler = (string?)null });
        }

        byte[] data;
        await using (var stream = file.OpenReadStream())
        {
            using var buffer = new MemoryStream((int)file.Length);
            await stream.CopyToAsync(buffer, cancellationToken);
            data = buffer.ToArray();
        }

        return Done(id, await service.UploadImageAsync(id, new FloorPlanUpload(data, file.FileName), cancellationToken), "Floor plan image saved.");
    }

    public async Task<IActionResult> OnPostDeleteAsync(Guid id, CancellationToken cancellationToken) =>
        Done(id, await service.DeletePlanAsync(id, cancellationToken), "Floor plan removed.");

    public async Task<IActionResult> OnPostSaveLayoutAsync(Guid id, string? layout, string? rowVersion, CancellationToken cancellationToken)
    {
        var input = ParseLayout(layout);
        if (input is null)
        {
            TempData.AddStatusMessage(StatusLevel.Danger, "The layout could not be read. Reload the page and try again.");
            return RedirectToPage(new { id, handler = (string?)null });
        }

        var result = await service.SaveLayoutAsync(id, input, rowVersion, cancellationToken);
        var saved = result.Value;
        return Done(id, result, saved is null ? string.Empty
            : $"Layout saved: {saved.DeskCount} {(saved.DeskCount == 1 ? "desk" : "desks")} and {saved.AreaCount} {(saved.AreaCount == 1 ? "area" : "areas")} on the plan.");
    }

    /// <summary>Initial editor state for floor-plan-editor.js (serialized into a JSON script block).</summary>
    public object EditorData() => new
    {
        desks = Editor.Desks.Select(d => new
        {
            id = d.Id,
            code = d.Code,
            label = string.IsNullOrEmpty(d.Name) ? d.Code : $"{d.Code} ({d.Name})",
            areaId = d.AreaId,
            active = d.IsActive,
            bookable = d.IsBookable,
            x = d.Position?.X,
            y = d.Position?.Y,
            w = d.Position?.Width,
            h = d.Position?.Height,
            r = d.Position?.Rotation,
        }),
        areas = Editor.Areas.Select(a => new
        {
            id = a.Id,
            name = a.Name,
            active = a.IsActive,
            x = a.Shape?.X,
            y = a.Shape?.Y,
            w = a.Shape?.Width,
            h = a.Shape?.Height,
        }),
    };

    internal static FloorPlanLayoutInput? ParseLayout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 2_000_000)
        {
            return null;
        }

        try
        {
            var posted = JsonSerializer.Deserialize<PostedLayout>(json, JsonOptions);
            if (posted is null)
            {
                return null;
            }

            return new FloorPlanLayoutInput(
                [.. (posted.Desks ?? []).Select(d => new DeskPlacementInput(d.Id, d.X, d.Y, d.W, d.H, d.R ?? 0))],
                [.. (posted.Areas ?? []).Select(a => new AreaShapeInput(a.Id, a.X, a.Y, a.W, a.H))]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private IActionResult Done(Guid id, AdminResult result, string successMessage)
    {
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(StatusLevel.Success, successMessage);
        }
        else
        {
            TempData.AddStatusMessage(
                StatusLevel.Danger,
                result.Outcome == AdminOutcome.Conflict ? AdminResults.ConflictMessage : string.Join(" ", result.Errors.Values));
        }

        return RedirectToPage(new { id, handler = (string?)null });
    }

    private sealed record PostedLayout(List<PostedDesk>? Desks, List<PostedArea>? Areas);

    private sealed record PostedDesk(Guid Id, double X, double Y, double? W, double? H, double? R);

    private sealed record PostedArea(Guid Id, double X, double Y, double W, double H);
}
