using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Admin;

namespace OfficeBooking.Web.Ui;

/// <summary>Maps <see cref="AdminResult"/> outcomes onto Razor Pages responses and form errors.</summary>
public static class AdminResults
{
    /// <summary>Message shown when a save hit a stale row version.</summary>
    public const string ConflictMessage =
        "Someone else changed this item while you were editing. Reload the page to see the latest version, then apply your changes again.";

    /// <summary>
    /// 404 for <see cref="AdminOutcome.NotFound"/>, 403 for <see cref="AdminOutcome.Forbidden"/>; <c>null</c> for
    /// outcomes the page handles itself (success, invalid input, conflict).
    /// </summary>
    public static IActionResult? ToHttpFailure(this PageModel page, AdminResult result)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(result);
        return result.Outcome switch
        {
            AdminOutcome.NotFound => page.NotFound(),
            AdminOutcome.Forbidden => page.Forbid(),
            _ => null,
        };
    }

    /// <summary>Adds validation and conflict errors to <paramref name="modelState"/> (field keys get <paramref name="prefix"/>).</summary>
    public static void AddErrors(this ModelStateDictionary modelState, AdminResult result, string prefix = "Input")
    {
        ArgumentNullException.ThrowIfNull(modelState);
        ArgumentNullException.ThrowIfNull(result);

        if (result.Outcome == AdminOutcome.Conflict)
        {
            modelState.AddModelError(string.Empty, ConflictMessage);
            return;
        }

        foreach (var (field, message) in result.Errors)
        {
            modelState.AddModelError(string.IsNullOrEmpty(field) ? string.Empty : $"{prefix}.{field}", message);
        }
    }
}
