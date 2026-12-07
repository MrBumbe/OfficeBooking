using Microsoft.AspNetCore.Mvc.RazorPages;
using OfficeBooking.Application.Common.Changelog;
using OfficeBooking.Web.Ui;

namespace OfficeBooking.Web.Pages;

/// <summary>
/// What changed in each release (T37, ADR-072). Every signed-in user (fallback policy) – like the version in the footer
/// that links here; the history comes from the running build, so it never lists releases the server does not have.
/// </summary>
public class ChangelogModel : PageModel
{
    public ChangelogDocument Changelog { get; private set; } = ChangelogDocument.Empty;

    public string Version => AppInfo.Version;

    public void OnGet() => Changelog = AppChangelog.Current;
}
