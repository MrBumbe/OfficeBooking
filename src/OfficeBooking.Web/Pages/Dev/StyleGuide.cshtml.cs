using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages.Dev;

/// <summary>
/// Living style guide for the design system (Development/Testing only – 404 elsewhere).
/// Used for visual review (scripts/screenshot.ps1) and to try out status-message toasts.
/// </summary>
public class StyleGuideModel(IWebHostEnvironment environment) : PageModel
{
    [BindProperty]
    public StatusLevel Level { get; set; } = StatusLevel.Success;

    [BindProperty]
    [Required]
    [StringLength(200)]
    [Display(Name = "Message")]
    public string Message { get; set; } = "Desk A07 booked for Thursday.";

    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!environment.IsDevelopment() && !environment.IsEnvironment("Testing"))
        {
            context.Result = NotFound();
        }
    }

    public void OnGet()
    {
    }

    public IActionResult OnPostToast()
    {
        if (!ModelState.IsValid || !Enum.IsDefined(Level))
        {
            return Page();
        }

        TempData.AddStatusMessage(Level, Message);
        return RedirectToPage();
    }
}
