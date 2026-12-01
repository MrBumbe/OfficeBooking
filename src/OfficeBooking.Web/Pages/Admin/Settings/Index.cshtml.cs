using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Maintenance;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Settings;

/// <summary>
/// System settings (T20, ADR-051): retention periods + a manual cleanup run. Global Admins only – policy here, on top of
/// the /Admin folder policy, plus the role check in the service.
/// </summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
public class IndexModel(ISystemSettingsService service) : PageModel
{
    [BindProperty]
    public SettingsForm Input { get; set; } = new();

    /// <summary>Row versions of the settings the form was rendered from.</summary>
    [BindProperty]
    public string? VersionStamp { get; set; }

    public SystemSettingsDetails Details { get; private set; } = null!;

    public bool IsConflict { get; private set; }

    public async Task<IActionResult> OnGetAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
        {
            return failure;
        }

        VersionStamp = Details.VersionStamp;
        Input = SettingsForm.From(Details.Retention);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
        {
            return failure;
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await service.SaveAsync(Input.ToInput(), VersionStamp, cancellationToken);
        if (this.ToHttpFailure(result) is { } saveFailure)
        {
            return saveFailure;
        }

        if (!result.Succeeded)
        {
            IsConflict = result.Outcome == AdminOutcome.Conflict;
            ModelState.AddErrors(result);
            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, "System settings saved. The next cleanup uses the new values.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostRunCleanupAsync(CancellationToken cancellationToken)
    {
        var result = await service.RunCleanupAsync(cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        var (level, message) = Describe(result.Value);
        TempData.AddStatusMessage(level, message);
        return RedirectToPage();
    }

    private static (StatusLevel Level, string Message) Describe(RetentionCleanupResult? run)
    {
        if (run is null)
        {
            return (StatusLevel.Warning, "A cleanup is already running. Try again in a moment.");
        }

        var summary = $"{Count(run.SystemLogsDeleted, "log row")}, {Count(run.AuditEntriesDeleted, "audit row")} and "
                      + $"{Count(run.LogFilesDeleted, "log file")} deleted; {Count(run.GuestBookingsAnonymized, "guest booking")} anonymised.";
        return run.Succeeded
            ? (StatusLevel.Success, "Cleanup finished: " + summary)
            : (StatusLevel.Danger, $"Cleanup finished with errors ({string.Join(", ", run.FailedParts)} failed – see System logs): " + summary);
    }

    private static string Count(int count, string noun) => count == 1 ? $"1 {noun}" : $"{count:N0} {noun}s";

    private async Task<IActionResult?> LoadAsync(CancellationToken cancellationToken)
    {
        var result = await service.GetAsync(cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        Details = result.Value!;
        return null;
    }

    /// <summary>Retention periods in days. The service validates the ranges as well.</summary>
    public sealed class SettingsForm
    {
        [Required(ErrorMessage = "Enter the number of days.")]
        [Range(1, 3650, ErrorMessage = "Enter a whole number of days between 1 and 3650.")]
        [Display(Name = "System logs (database)")]
        public int? LogRetentionDays { get; set; }

        [Required(ErrorMessage = "Enter the number of days.")]
        [Range(1, 3650, ErrorMessage = "Enter a whole number of days between 1 and 3650.")]
        [Display(Name = "Log files (server)")]
        public int? LogFileRetentionDays { get; set; }

        [Required(ErrorMessage = "Enter the number of days.")]
        [Range(30, 3650, ErrorMessage = "Enter a whole number of days between 30 and 3650.")]
        [Display(Name = "Audit trail")]
        public int? AuditRetentionDays { get; set; }

        [Required(ErrorMessage = "Enter the number of days.")]
        [Range(1, 3650, ErrorMessage = "Enter a whole number of days between 1 and 3650.")]
        [Display(Name = "Guest names on bookings")]
        public int? GuestDataRetentionDays { get; set; }

        public static SettingsForm From(RetentionSettings settings) => new()
        {
            LogRetentionDays = settings.LogRetentionDays,
            LogFileRetentionDays = settings.LogFileRetentionDays,
            AuditRetentionDays = settings.AuditRetentionDays,
            GuestDataRetentionDays = settings.GuestDataRetentionDays,
        };

        public SystemSettingsInput ToInput() => new()
        {
            LogRetentionDays = LogRetentionDays,
            LogFileRetentionDays = LogFileRetentionDays,
            AuditRetentionDays = AuditRetentionDays,
            GuestDataRetentionDays = GuestDataRetentionDays,
        };
    }
}
