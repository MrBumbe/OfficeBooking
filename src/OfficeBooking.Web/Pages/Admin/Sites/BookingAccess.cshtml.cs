using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Domain.Users;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Sites;

/// <summary>
/// Who can book on a site (T17k, ADR-046): AD groups and single people, each until further notice or through a last
/// day. Site Admins of the site and Global Admins (page policy + service check on the site read from the database).
/// </summary>
public class BookingAccessModel(ISiteBookingAccessService service) : PageModel
{
    public SiteBookingAccess Access { get; private set; } = null!;

    public AddUserInput AddUser { get; set; } = new();

    public AddGroupInput AddGroup { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(Guid siteId, CancellationToken cancellationToken) =>
        await LoadAsync(siteId, cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAddUserAsync(Guid siteId, [Bind(Prefix = nameof(AddUser))] AddUserInput input, CancellationToken cancellationToken)
    {
        AddUser = input ?? new AddUserInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(siteId, cancellationToken) ?? Page();
        }

        var result = await service.AddUserAsync(siteId, AddUser.Username, AddUser.LastDay, cancellationToken);
        if (this.Completed(result, $"{AddUser.Username} can now book on this site {Until(AddUser.LastDay)}.", () => Back(siteId)) is { } done)
        {
            return done;
        }

        ModelState.AddErrors(result, nameof(AddUser));
        return await LoadAsync(siteId, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostAddGroupAsync(Guid siteId, [Bind(Prefix = nameof(AddGroup))] AddGroupInput input, CancellationToken cancellationToken)
    {
        AddGroup = input ?? new AddGroupInput();
        if (!ModelState.IsValid)
        {
            return await LoadAsync(siteId, cancellationToken) ?? Page();
        }

        var result = await service.AddGroupAsync(siteId, AddGroup.GroupName, AddGroup.LastDay, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(
                result.Value!.VerifiedInDirectory ? StatusLevel.Success : StatusLevel.Warning,
                result.Value.VerifiedInDirectory
                    ? $"Members of {AddGroup.GroupName} can now book on this site {Until(AddGroup.LastDay)}."
                    : $"{AddGroup.GroupName} was added, but the directory could not be reached to confirm that the group exists. Check the name.");
            return Back(siteId);
        }

        ModelState.AddErrors(result, nameof(AddGroup));
        return await LoadAsync(siteId, cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostLastDayAsync(Guid siteId, Guid grantId, DateOnly? lastDay, bool cancelBookings, CancellationToken cancellationToken)
    {
        if (await ListedAsync(siteId, grantId, cancellationToken) is { } notListed)
        {
            return notListed;
        }

        var result = await service.SetLastDayAsync(grantId, lastDay, cancelBookings, cancellationToken);
        return Done(siteId, result, lastDay is null ? "Access is now until further notice." : $"Access now ends after {Format(lastDay.Value)}.");
    }

    public async Task<IActionResult> OnPostRemoveAsync(Guid siteId, Guid grantId, bool cancelBookings, CancellationToken cancellationToken)
    {
        if (await ListedAsync(siteId, grantId, cancellationToken) is { } notListed)
        {
            return notListed;
        }

        var result = await service.RemoveAsync(grantId, cancelBookings, cancellationToken);
        return Done(siteId, result, "Access removed.");
    }

    /// <summary>Text for a grant's period.</summary>
    public static string Period(SiteAccessGrantItem grant)
    {
        ArgumentNullException.ThrowIfNull(grant);
        return grant.LastDay is not { } day ? "Until further notice"
            : grant.HasEnded ? "Ended " + Format(day)
            : "Until " + Format(day);
    }

    public static string Format(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string Until(DateOnly? lastDay) => lastDay is { } day ? "until " + Format(day) : "until further notice";

    private IActionResult Done(Guid siteId, AdminResult<SiteAccessChange> result, string message)
    {
        if (result.Succeeded && result.Value is { } change)
        {
            if (change.DirectoryUnavailable)
            {
                TempData.AddStatusMessage(StatusLevel.Warning, message + " The directory could not be reached, so bookings were kept – cancel them by hand if needed.");
                return Back(siteId);
            }

            if (change.CancelledBookings > 0)
            {
                message += $" {change.CancelledBookings} future booking{(change.CancelledBookings == 1 ? " was" : "s were")} cancelled.";
            }
        }

        return this.Toast(result, message, () => Back(siteId));
    }

    private RedirectToPageResult Back(Guid siteId) => RedirectToPage("BookingAccess", new { siteId });

    /// <summary>Only grants listed on this site's page (the service authorizes by the grant's own site).</summary>
    private async Task<IActionResult?> ListedAsync(Guid siteId, Guid grantId, CancellationToken cancellationToken)
    {
        if (await LoadAsync(siteId, cancellationToken) is { } page)
        {
            return page;
        }

        return Access.Grants.Any(g => g.Id == grantId) ? null : NotFound();
    }

    private async Task<IActionResult?> LoadAsync(Guid siteId, CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(siteId, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Access = result.Value!;
        return null;
    }

    /// <summary>"Add a person" form.</summary>
    public sealed class AddUserInput
    {
        [Required(ErrorMessage = "Enter the user's sign-in name.")]
        [StringLength(Domain.Users.User.DomainUsernameMaxLength)]
        [Display(Name = "Sign-in name")]
        public string? Username { get; set; }

        /// <summary>Empty = until further notice.</summary>
        [Display(Name = "Last day")]
        public DateOnly? LastDay { get; set; }
    }

    /// <summary>"Add an AD group" form.</summary>
    public sealed class AddGroupInput
    {
        [Required(ErrorMessage = "Enter the group's name.")]
        [StringLength(RoleGroupMapping.GroupNameMaxLength)]
        [Display(Name = "AD group")]
        public string? GroupName { get; set; }

        /// <summary>Empty = until further notice.</summary>
        [Display(Name = "Last day")]
        public DateOnly? LastDay { get; set; }
    }
}
