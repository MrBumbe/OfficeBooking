using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Holidays;

/// <summary>
/// Holiday calendars (T33, ADR-063) – Global Admins: the calendars with their years and sites, years missing from a
/// calendar in use, create a calendar (optionally from built-in rules) and the reminder e-mail opt-in.
/// </summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
public class IndexModel(IHolidayCalendarAdminService service) : PageModel
{
    public HolidayCalendarOverview Overview { get; private set; } = null!;

    [BindProperty]
    public CreateCalendarForm Input { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken) =>
        await LoadAsync(cancellationToken) ?? Page();

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return await LoadAsync(cancellationToken) ?? Page();
        }

        var result = await service.CreateAsync(Input.Name, Input.RuleSet, cancellationToken);
        if (this.Completed(result, $"Holiday calendar \"{Input.Name?.Trim()}\" created.", () => RedirectToPage("Calendar", new { id = result.Value })) is { } done)
        {
            return done;
        }

        ModelState.AddErrors(result);
        return await LoadAsync(cancellationToken) ?? Page();
    }

    public async Task<IActionResult> OnPostReminderAsync([FromForm] bool subscribed, CancellationToken cancellationToken) =>
        this.Toast(
            await service.SetReminderAsync(subscribed, cancellationToken),
            subscribed ? "You will get the holiday reminder e-mail." : "Holiday reminder e-mail switched off.",
            () => RedirectToPage("Index"));

    public async Task<IActionResult> OnPostDeleteAsync(Guid calendarId, CancellationToken cancellationToken) =>
        this.Toast(await service.DeleteAsync(calendarId, cancellationToken), "Holiday calendar deleted.", () => RedirectToPage("Index"));

    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        var result = await service.ListAsync(cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Overview = result.Value!;
        return null;
    }
}

/// <summary>New calendar: a name and optionally a built-in rule set.</summary>
public sealed class CreateCalendarForm
{
    [Required]
    [StringLength(HolidayCalendar.NameMaxLength)]
    public string? Name { get; set; }

    /// <summary>Key of <see cref="HolidayRules.RuleSets"/>; empty = import or enter by hand.</summary>
    [Display(Name = "Built-in rules")]
    [StringLength(HolidayCalendar.RuleSetMaxLength)]
    public string? RuleSet { get; set; }
}
