namespace OfficeBooking.Application.Admin.Reports;

/// <summary>
/// The monthly report e-mail (T30, ADR-056), configuration section <c>ReportMail</c>. The SMTP server is configured in
/// the section <c>Smtp</c>; the schedule of the job (check interval) lives in Infrastructure under the same section.
/// </summary>
public sealed class ReportMailOptions
{
    public const string SectionName = "ReportMail";

    /// <summary>Off by default: needs <see cref="BaseUrl"/> and an SMTP server. Subscribing works either way.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Public address of the app as users open it (<c>https://booking.company.example/</c>, including a virtual directory
    /// if any). The links in the e-mail are built from it – never from a request.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>Site-local time of day on the first open day of the month when the links are sent.</summary>
    public TimeOnly SendTime { get; set; } = new(7, 0);

    /// <summary>
    /// How long after <see cref="SendTime"/> a link is still sent – covers downtime and retries. Later, the month is
    /// left out (no surprise mail in the middle of the month, e.g. right after subscribing).
    /// </summary>
    public TimeSpan CatchUpWindow { get; set; } = TimeSpan.FromDays(2);

    /// <summary>Attempts per recipient and month before giving up (an Error is logged then).</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>Wait between attempts for the same recipient.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>
    /// The configuration problems that stop the e-mail from working (empty when <see cref="Enabled"/> is off or all is
    /// fine).
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        if (!Enabled)
        {
            return [];
        }

        List<string> errors = [];
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            errors.Add($"'{SectionName}:{nameof(BaseUrl)}' must be the absolute http(s) address of the app (e.g. https://booking.company.example/).");
        }

        if (CatchUpWindow <= TimeSpan.Zero)
        {
            errors.Add($"'{SectionName}:{nameof(CatchUpWindow)}' must be positive.");
        }

        if (MaxAttempts < 1)
        {
            errors.Add($"'{SectionName}:{nameof(MaxAttempts)}' must be at least 1.");
        }

        if (RetryDelay < TimeSpan.Zero)
        {
            errors.Add($"'{SectionName}:{nameof(RetryDelay)}' must not be negative.");
        }

        return errors;
    }

    /// <summary><see cref="BaseUrl"/> with a trailing slash, so relative links keep a virtual directory.</summary>
    public Uri BaseUri()
    {
        var value = BaseUrl?.Trim() ?? throw new InvalidOperationException($"'{SectionName}:{nameof(BaseUrl)}' is not configured.");
        return new Uri(value.EndsWith('/') ? value : value + "/", UriKind.Absolute);
    }
}
