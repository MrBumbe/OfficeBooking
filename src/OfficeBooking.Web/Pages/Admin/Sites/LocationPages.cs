using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>Model of the <c>_LocationBreadcrumb</c> partial.</summary>
/// <param name="Path">Ancestors shown as links.</param>
/// <param name="Current">Label of the current page (last crumb).</param>
/// <param name="ShowInactiveNotice">Show a notice when an ancestor is deactivated (details pages).</param>
public sealed record LocationBreadcrumb(LocationPath Path, string Current, bool ShowInactiveNotice = false);

/// <summary>Model of the <c>_ChildRowActions</c> partial (buttons of one row in a details page's child list).</summary>
/// <param name="EditPage">Razor page that edits the child (route value <c>id</c> = child id).</param>
/// <param name="ParentId">Id of the page's own entity (route value <c>id</c> of the posts).</param>
/// <param name="ChildId">Id of the row's location.</param>
/// <param name="Name">Display name used in labels and confirmations.</param>
/// <param name="IsActive">Shows deactivate or reactivate.</param>
/// <param name="CanDelete">Shows delete (nothing references the location).</param>
/// <param name="DeactivateHint">Appended to the deactivate confirmation.</param>
/// <param name="IsBookable">Desks only: shows the bookable toggle.</param>
public sealed record ChildRowActions(
    string EditPage,
    Guid ParentId,
    Guid ChildId,
    string Name,
    bool IsActive,
    bool CanDelete,
    string DeactivateHint,
    bool? IsBookable = null);

/// <summary>
/// Details page of a location that lists child locations: deactivate/reactivate the page's own entity and
/// deactivate/reactivate/delete a child. Every change is authorized by the service against the site stored in the
/// database for that entity – the route only identifies rows and the page to return to.
/// </summary>
public abstract class LocationChildrenPageModel : PageModel
{
    /// <summary>"Floor", "Area", "Desk" … – used in status messages.</summary>
    protected abstract string Noun { get; }

    protected abstract string ChildNoun { get; }

    protected abstract Task<AdminResult> SetActiveAsync(Guid id, bool active, CancellationToken cancellationToken);

    protected abstract Task<AdminResult> SetChildActiveAsync(Guid childId, bool active, CancellationToken cancellationToken);

    protected abstract Task<AdminResult> DeleteChildAsync(Guid childId, CancellationToken cancellationToken);

    public async Task<IActionResult> OnPostDeactivateAsync(Guid id, CancellationToken cancellationToken) =>
        Done(id, await SetActiveAsync(id, active: false, cancellationToken), $"{Noun} deactivated. Nothing in it can be booked.");

    public async Task<IActionResult> OnPostReactivateAsync(Guid id, CancellationToken cancellationToken) =>
        Done(id, await SetActiveAsync(id, active: true, cancellationToken), $"{Noun} reactivated.");

    public async Task<IActionResult> OnPostDeactivateChildAsync(Guid id, Guid childId, CancellationToken cancellationToken) =>
        Done(id, await SetChildActiveAsync(childId, active: false, cancellationToken), $"{ChildNoun} deactivated.");

    public async Task<IActionResult> OnPostReactivateChildAsync(Guid id, Guid childId, CancellationToken cancellationToken) =>
        Done(id, await SetChildActiveAsync(childId, active: true, cancellationToken), $"{ChildNoun} reactivated.");

    public async Task<IActionResult> OnPostDeleteChildAsync(Guid id, Guid childId, CancellationToken cancellationToken) =>
        Done(id, await DeleteChildAsync(childId, cancellationToken), $"{ChildNoun} deleted.");

    /// <summary>Maps the outcome to 403/404 or a status toast, then redirects back to this page (PRG).</summary>
    protected IActionResult Done(Guid id, AdminResult result, string successMessage)
    {
        ArgumentNullException.ThrowIfNull(result);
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

        return RedirectToPage(new { id, handler = (string?)null, childId = (Guid?)null });
    }
}

/// <summary>
/// Model of the <c>_LocationHeader</c> partial: title, inactive badge, edit and deactivate/reactivate buttons, and a
/// "History" link (T19) when <c>AuditEntityType</c> (e.g. <c>Floor</c>) and <c>SiteId</c> are given.
/// </summary>
public sealed record LocationHeader(
    string Name, string Lead, string EditPage, Guid Id, bool IsActive, string DeactivateHint, string? AuditEntityType = null, Guid? SiteId = null);

/// <summary>Extends a <see cref="LocationPath"/> by one level (e.g. the breadcrumb of a floor's child pages).</summary>
public static class LocationPathExtensions
{
    public static LocationPath WithBuilding(this LocationPath path, Guid id, string name, bool isActive)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path with { BuildingId = id, BuildingName = name, InactiveAncestor = path.InactiveAncestor ?? (isActive ? null : name) };
    }

    public static LocationPath WithFloor(this LocationPath path, Guid id, string name, bool isActive)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path with { FloorId = id, FloorName = name, InactiveAncestor = path.InactiveAncestor ?? (isActive ? null : name) };
    }

    public static LocationPath WithArea(this LocationPath path, Guid id, string name, bool isActive)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path with { AreaId = id, AreaName = name, InactiveAncestor = path.InactiveAncestor ?? (isActive ? null : name) };
    }
}
