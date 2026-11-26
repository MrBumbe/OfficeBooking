namespace OfficeBooking.Application.Admin.Logs;

/// <summary>
/// System log filter (T18). All criteria are optional and combined with AND; <paramref name="Page"/> is 1-based and
/// clamped to the available pages. Dates are UTC calendar days (inclusive).
/// </summary>
/// <remarks>
/// <para><c>User</c>: Part of <c>DOMAIN\name</c> (case-insensitive).</para>
/// <para><c>MinimumLevel</c>: One of <see cref="SystemLogLevels.All"/>; this level and the more severe ones. Unknown = all.</para>
/// <para><c>SiteId</c> / <c>WithoutSite</c>: Entries of one site, or entries without a site (Global Admin only).</para>
/// <para><c>Module</c>: Exact module name (case-insensitive), e.g. <c>Booking</c>.</para>
/// <para><c>Text</c>: Part of the message, exception or request path (case-insensitive).</para>
/// <para><c>CorrelationId</c>: Exact correlation id – all entries of one request.</para>
/// </remarks>
public sealed record SystemLogSearch(
    string? User = null,
    DateOnly? From = null,
    DateOnly? To = null,
    string? MinimumLevel = null,
    Guid? SiteId = null,
    bool WithoutSite = false,
    string? Module = null,
    string? Text = null,
    string? CorrelationId = null,
    int Page = 1);

/// <summary>Level names as stored in <c>system_logs.level</c>, least severe first (ADR-026).</summary>
public static class SystemLogLevels
{
    public const string Trace = "Trace";
    public const string Debug = "Debug";
    public const string Information = "Information";
    public const string Warning = "Warning";
    public const string Error = "Error";
    public const string Critical = "Critical";

    public static readonly IReadOnlyList<string> All = [Trace, Debug, Information, Warning, Error, Critical];

    /// <summary>
    /// <paramref name="minimumLevel"/> and the more severe levels; <c>null</c> when the level is empty or unknown (no filter).
    /// </summary>
    public static IReadOnlyList<string>? AtLeast(string? minimumLevel)
    {
        var index = -1;
        for (var i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i], minimumLevel?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                index = i;
                break;
            }
        }

        return index <= 0 ? null : [.. All.Skip(index)];
    }

    /// <summary>The canonical spelling of <paramref name="level"/>, or <c>null</c> when unknown.</summary>
    public static string? Normalize(string? level) =>
        All.FirstOrDefault(l => string.Equals(l, level?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Module names used by the application's log events (for the filter's suggestions; other values still work).</summary>
public static class SystemLogModules
{
    public static readonly IReadOnlyList<string> Known = ["Admin", "Booking", "Database", "Http", "Identity", "Security", "Web"];
}

/// <summary>A row of the system log list. <c>Message</c> is shortened to <see cref="SystemLogQueries.ListMessageLength"/>.</summary>
public sealed record SystemLogListItem(
    long Id,
    DateTimeOffset Timestamp,
    string Level,
    string Message,
    string? Module,
    string? Action,
    string? Username,
    Guid? SiteId,
    string? SiteName,
    bool HasException,
    string? CorrelationId);

/// <summary>Everything about one log entry, plus the other entries of the same request (visible to the viewer).</summary>
/// <remarks>
/// <para><c>Properties</c>: Remaining structured properties as indented JSON.</para>
/// <para><c>Related</c>: Entries with the same correlation id in the viewer's scope, oldest first (at most
/// <see cref="SystemLogQueries.RelatedLimit"/>), including this one.</para>
/// <para><c>RelatedTotal</c>: Number of such entries (may exceed the list).</para>
/// </remarks>
public sealed record SystemLogDetails(
    long Id,
    DateTimeOffset Timestamp,
    string Level,
    string Message,
    string? MessageTemplate,
    string? Module,
    string? Action,
    string? Username,
    Guid? SiteId,
    string? SiteName,
    string? Exception,
    string? StackTrace,
    string? CorrelationId,
    string? RequestPath,
    string? Properties,
    IReadOnlyList<SystemLogListItem> Related,
    int RelatedTotal);
