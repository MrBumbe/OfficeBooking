using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Application.Maintenance;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Web.Security;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Admin.Settings;

/// <summary>
/// System settings (T20, ADR-051): branding – app name and logo (T31, ADR-061), retention periods + a manual cleanup run,
/// the e-mail (SMTP) status with a test e-mail (T30b, ADR-056), and the installed version + server updater status
/// (T35e, ADR-064) with the switch that pauses automatic updates (T35f, ADR-065). Global Admins only – policy here, on top of the
/// /Admin folder policy, plus the role check in the services. The branding and retention forms post separately; each
/// handler refills the other form from the database.
/// </summary>
[Authorize(Policy = AppPolicies.RequireGlobalAdmin)]
[RequestSizeLimit(UploadRequestLimit)]
[RequestFormLimits(MultipartBodyLengthLimit = UploadRequestLimit)]
public class IndexModel(
    ISystemSettingsService service,
    IEmailTestService email,
    IBrandingAdminService brandingService,
    IUpdateStatusService updates,
    IAutomaticUpdateSwitchService updateSwitch) : PageModel
{
    /// <summary>The logo limit plus room for the multipart envelope and the other fields.</summary>
    public const long UploadRequestLimit = BrandLogo.MaxBytes + (64 * 1024);

    private const string BrandPrefix = nameof(Brand);

    /// <summary>The branding form (name, show-name option); the logo file is a handler parameter.</summary>
    [BindProperty]
    public BrandingForm Brand { get; set; } = new();

    /// <summary>Row versions of the branding the form was rendered from.</summary>
    [BindProperty]
    public string? BrandingVersionStamp { get; set; }

    public BrandingDetails Branding { get; private set; } = null!;

    public bool IsBrandingConflict { get; private set; }

    /// <summary>Saves the name and option, and the logo when a file was chosen.</summary>
    public async Task<IActionResult> OnPostBrandingAsync(IFormFile? logo, CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
        {
            return failure;
        }

        KeepOnly(BrandPrefix);
        Input = SettingsForm.From(Details.Retention);
        VersionStamp = Details.VersionStamp;

        BrandingLogoUpload? upload = null;
        if (logo is { Length: > 0 })
        {
            if (logo.Length > BrandLogo.MaxBytes)
            {
                ModelState.AddModelError($"{BrandPrefix}.Logo", $"The file is too large (max {BrandLogo.MaxBytes / 1024} KB).");
                return Page();
            }

            await using var stream = logo.OpenReadStream();
            using var buffer = new MemoryStream((int)logo.Length);
            await stream.CopyToAsync(buffer, cancellationToken);
            upload = new BrandingLogoUpload(buffer.ToArray(), logo.FileName);
        }

        var result = await brandingService.SaveAsync(Brand.ToInput(), upload, BrandingVersionStamp, cancellationToken);
        if (this.ToHttpFailure(result) is { } saveFailure)
        {
            return saveFailure;
        }

        if (!result.Succeeded)
        {
            // A conflict is shown in the branding card (the model-level summary belongs to the retention form).
            IsBrandingConflict = result.Outcome == AdminOutcome.Conflict;
            if (!IsBrandingConflict)
            {
                ModelState.AddErrors(result, BrandPrefix);
            }

            return Page();
        }

        TempData.AddStatusMessage(StatusLevel.Success, "Branding saved.");
        return RedirectToPage();
    }

    /// <summary>Removes the logo; the default mark is shown again.</summary>
    public async Task<IActionResult> OnPostRemoveLogoAsync(CancellationToken cancellationToken)
    {
        var result = await brandingService.RemoveLogoAsync(BrandingVersionStamp, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Outcome == AdminOutcome.Conflict)
        {
            TempData.AddStatusMessage(StatusLevel.Warning, "The branding was changed by someone else meanwhile. Check the current logo and try again.");
        }
        else
        {
            TempData.AddStatusMessage(StatusLevel.Success, "Logo removed.");
        }

        return RedirectToPage();
    }
    /// <summary>SMTP status and the admin's own address for the test e-mail.</summary>
    public EmailTestStatus EmailStatus { get; private set; } = null!;

    /// <summary>Running version and what the server updater reported (read-only).</summary>
    public UpdateStatusDetails UpdateStatus { get; private set; } = null!;

    /// <summary>The Global Admin switch for automatic updates (T35f).</summary>
    public AutomaticUpdateSwitchDetails UpdateSwitch { get; private set; } = null!;

    /// <summary>Pauses (<paramref name="enabled"/> = false) or allows automatic updates by the server updater.</summary>
    public async Task<IActionResult> OnPostAutomaticUpdatesAsync(bool enabled, string? switchVersionStamp, CancellationToken cancellationToken)
    {
        var result = await updateSwitch.SetAsync(enabled, switchVersionStamp, cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(
                StatusLevel.Success,
                enabled ? "Automatic updates allowed again." : "Automatic updates paused. The server updater installs nothing until you allow them again.");
        }
        else if (result.Outcome == AdminOutcome.Conflict)
        {
            TempData.AddStatusMessage(StatusLevel.Warning, "The automatic updates setting was changed by someone else meanwhile. Check it and try again.");
        }
        else
        {
            TempData.AddStatusMessage(StatusLevel.Danger, result.Errors.Values.FirstOrDefault() ?? "The setting could not be changed.");
        }

        return RedirectToPage();
    }

    /// <summary>Sends a test e-mail to the signed-in Global Admin and shows the outcome.</summary>
    public async Task<IActionResult> OnPostTestEmailAsync(CancellationToken cancellationToken)
    {
        var result = await email.SendTestAsync(cancellationToken);
        if (this.ToHttpFailure(result) is { } failure)
        {
            return failure;
        }

        if (result.Succeeded)
        {
            TempData.AddStatusMessage(StatusLevel.Success, "Test e-mail sent to your address. Check your inbox (and the spam folder).");
        }
        else
        {
            var reason = result.Errors.Values.FirstOrDefault() ?? "The test e-mail could not be sent.";
            TempData.AddStatusMessage(StatusLevel.Danger, reason);
        }

        return RedirectToPage();
    }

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
        ResetBrandingForm();
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(CancellationToken cancellationToken)
    {
        if (await LoadAsync(cancellationToken) is { } failure)
        {
            return failure;
        }

        KeepOnly(nameof(Input));
        ResetBrandingForm();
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
        var emailStatus = await email.GetStatusAsync(cancellationToken);
        if (this.ToHttpFailure(emailStatus) is { } emailFailure)
        {
            return emailFailure;
        }

        EmailStatus = emailStatus.Value!;

        var branding = await brandingService.GetAsync(cancellationToken);
        if (this.ToHttpFailure(branding) is { } brandingFailure)
        {
            return brandingFailure;
        }

        Branding = branding.Value!;

        var updateStatus = await updates.GetAsync(cancellationToken);
        if (this.ToHttpFailure(updateStatus) is { } updateFailure)
        {
            return updateFailure;
        }

        UpdateStatus = updateStatus.Value!;

        var switchState = await updateSwitch.GetAsync(cancellationToken);
        if (this.ToHttpFailure(switchState) is { } switchFailure)
        {
            return switchFailure;
        }

        UpdateSwitch = switchState.Value!;
        return null;
    }

    private void ResetBrandingForm()
    {
        Brand = BrandingForm.From(Branding);
        BrandingVersionStamp = Branding.VersionStamp;
    }

    /// <summary>
    /// After loading, drops the model state of the form that was not posted, so that form shows the stored values
    /// (the posted form's values and errors are kept).
    /// </summary>
    private void KeepOnly(string prefix)
    {
        foreach (var key in ModelState.Keys.Where(k => !k.StartsWith(prefix + ".", StringComparison.Ordinal) && k.Length > 0).ToList())
        {
            if (key is nameof(VersionStamp) && prefix == nameof(Input))
            {
                continue;
            }

            ModelState.Remove(key);
        }
    }

    /// <summary>App name and the show-name option (T31). The service validates the name.</summary>
    public sealed class BrandingForm
    {
        [Display(Name = "App name")]
        public string? Name { get; set; }

        [Display(Name = "Show the name next to the logo")]
        public bool ShowNameWithLogo { get; set; } = true;

        public static BrandingForm From(BrandingDetails details) => new()
        {
            Name = details.StoredName,
            ShowNameWithLogo = details.ShowNameWithLogo,
        };

        public BrandingInput ToInput() => new() { Name = Name, ShowNameWithLogo = ShowNameWithLogo };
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
