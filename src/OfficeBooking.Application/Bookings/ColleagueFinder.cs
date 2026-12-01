using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// "Find colleague" (T17o, ADR-049): everyone can search active colleagues by display name and see their bookings for the
/// next <see cref="ColleagueFinder.DaysAhead"/> days – only on sites the searcher reaches and where names are visible to
/// them (<see cref="BookedByVisibility"/>: the site shows names, or the searcher manages the site). Guest bookings are
/// never returned (managers find guests in the site bookings list). The searcher's own bookings are always shown.
/// </summary>
public interface IColleagueFinder
{
    Task<ColleagueSearchResult> SearchAsync(string? term, CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of a search. <see cref="Truncated"/> = more than <see cref="ColleagueFinder.MaxPeople"/> people matched (the
/// searcher should narrow the term); <see cref="TooShort"/> = the term was shorter than
/// <see cref="ColleagueFinder.MinTermLength"/> and nothing was searched.
/// </summary>
public sealed record ColleagueSearchResult(
    string Term,
    IReadOnlyList<ColleagueMatch> People,
    bool TooShort,
    bool Truncated)
{
    public static ColleagueSearchResult Empty(string term, bool tooShort) => new(term, [], tooShort, false);
}

/// <summary>A matching colleague – display name only (never the sign-in name or e-mail) – and their visible bookings.</summary>
public sealed record ColleagueMatch(Guid UserId, string DisplayName, bool IsMe, IReadOnlyList<ColleagueBooking> Bookings);

/// <summary>
/// One visible booking with its place and site-local times. <see cref="View"/> is the booking-page selection (date + slot)
/// that shows the booking's time, for the "show on the floor plan" link.
/// </summary>
public sealed record ColleagueBooking(
    Guid BookingId,
    Guid DeskId,
    string DeskCode,
    string? DeskName,
    string AreaName,
    Guid FloorId,
    string FloorName,
    string BuildingName,
    Guid SiteId,
    string SiteName,
    string TimeZoneId,
    DateTime StartLocal,
    DateTime EndLocal,
    BookingRequest View)
{
    public string DeskLabel => string.IsNullOrEmpty(DeskName) ? DeskCode : $"{DeskCode} ({DeskName})";
}

/// <inheritdoc cref="IColleagueFinder"/>
public sealed class ColleagueFinder(
    IAppDbContext db,
    ICurrentActor actor,
    IAccessScope scope,
    IBookingPolicyResolver policies,
    IClock clock) : IColleagueFinder
{
    /// <summary>Shorter terms return nothing (no browsing of the whole user list).</summary>
    public const int MinTermLength = 2;

    /// <summary>At most this many people per search (result cap instead of a rate limit, ADR-049).</summary>
    public const int MaxPeople = 20;

    /// <summary>Bookings that have not ended and start within this many days from now.</summary>
    public const int DaysAhead = 14;

    /// <summary>Longest term accepted (longer input is cut).</summary>
    public const int MaxTermLength = 100;

    public async Task<ColleagueSearchResult> SearchAsync(string? term, CancellationToken cancellationToken = default)
    {
        var trimmed = term?.Trim() ?? string.Empty;
        if (trimmed.Length > MaxTermLength)
        {
            trimmed = trimmed[..MaxTermLength];
        }

        if (trimmed.Length < MinTermLength)
        {
            return ColleagueSearchResult.Empty(trimmed, tooShort: trimmed.Length > 0);
        }

        // Display name only – the sign-in name is not searchable, so it cannot be probed (ADR-049 privacy).
        // ToUpper on both sides keeps the match case-insensitive on every provider (ADR-019).
        var upper = trimmed.ToUpperInvariant();
        var people = await db.Users.AsNoTracking()
            .Where(u => u.IsActive && u.DisplayName.ToUpper().Contains(upper))
            .OrderBy(u => u.DisplayName).ThenBy(u => u.Id)
            .Take(MaxPeople + 1)
            .Select(u => new { u.Id, u.DisplayName })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var truncated = people.Count > MaxPeople;
        if (truncated)
        {
            people.RemoveAt(people.Count - 1);
        }

        if (people.Count == 0)
        {
            return ColleagueSearchResult.Empty(trimmed, tooShort: false);
        }

        var now = clock.UtcNow;
        var until = now.AddDays(DaysAhead);
        var userIds = people.Select(p => p.Id).ToList();
        var rows = await (
                from b in db.Bookings.AsNoTracking()
                join d in db.Desks on b.DeskId equals d.Id
                join a in db.Areas on d.AreaId equals a.Id
                join f in db.Floors on a.FloorId equals f.Id
                join bu in db.Buildings on f.BuildingId equals bu.Id
                join s in db.Sites on d.SiteId equals s.Id
                where userIds.Contains(b.UserId)
                      && b.Status == BookingStatus.Active
                      && b.GuestName == null
                      && b.EndUtc > now
                      && b.StartUtc < until
                      && s.IsActive
                orderby b.StartUtc, b.Id
                select new BookingRow(
                    b.Id, b.UserId, b.StartUtc, b.EndUtc, d.Id, d.Code, d.Name, a.Name, f.Id, f.Name, bu.Name,
                    s.Id, s.Name, s.TimeZoneId, s.ShowBookedBy))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var me = actor.UserId;
        var visible = rows.Where(r => r.UserId == me || IsVisible(r, now)).ToList();

        var sitePolicies = new Dictionary<Guid, BookingPolicy>();
        foreach (var siteId in visible.Select(r => r.SiteId).Distinct())
        {
            sitePolicies[siteId] = (await policies.GetEffectivePolicyAsync(siteId, cancellationToken).ConfigureAwait(false)).Policy;
        }

        var byUser = visible.ToLookup(r => r.UserId);
        var matches = people
            .Select(p => new ColleagueMatch(
                p.Id,
                p.DisplayName,
                p.Id == me,
                [.. byUser[p.Id].Select(r => ToBooking(r, sitePolicies[r.SiteId]))]))
            .ToList();
        return new ColleagueSearchResult(trimmed, matches, TooShort: false, truncated);
    }

    /// <summary>The searcher reaches the site today and may see who booked there (or the person is in their team, T27).</summary>
    private bool IsVisible(BookingRow row, DateTimeOffset now) =>
        SiteReach.CanReach(scope, row.SiteId, row.TimeZoneId, now)
        && BookedByVisibility.CanSeeName(scope, row.SiteId, row.ShowBookedBy, row.UserId);

    private static ColleagueBooking ToBooking(BookingRow r, BookingPolicy policy)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(r.TimeZoneId);
        var start = TimeZoneInfo.ConvertTime(r.StartUtc, zone).DateTime;
        var end = TimeZoneInfo.ConvertTime(r.EndUtc, zone).DateTime;
        return new ColleagueBooking(
            r.Id, r.DeskId, r.DeskCode, r.DeskName, r.AreaName, r.FloorId, r.FloorName, r.BuildingName,
            r.SiteId, r.SiteName, r.TimeZoneId, start, end, MyBookingsQueries.CurrentRequest(policy, start, end));
    }

    private sealed record BookingRow(
        Guid Id, Guid UserId, DateTimeOffset StartUtc, DateTimeOffset EndUtc, Guid DeskId, string DeskCode, string? DeskName,
        string AreaName, Guid FloorId, string FloorName, string BuildingName, Guid SiteId, string SiteName, string TimeZoneId,
        bool ShowBookedBy);
}
