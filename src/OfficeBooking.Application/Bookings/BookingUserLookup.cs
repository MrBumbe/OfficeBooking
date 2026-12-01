using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Finds the person a manager books for (T17m, ADR-048): a colleague, or the host of a guest. Managers of the site
/// (Power Users, Site Managers, Site Admins, Global Admins – <c>CanManageBookings</c>) find every active user, Group
/// Managers only the members of their teams on the site (T27); only active users who signed in at least once exist.
/// Results carry the display name and sign-in name only (no e-mail).
/// </summary>
public interface IBookingUserLookup
{
    /// <summary>Active users whose display name or sign-in name contains <paramref name="term"/> (at most <see cref="BookingUserLookup.MaxResults"/>).</summary>
    Task<IReadOnlyList<BookingUserOption>> SearchAsync(Guid siteId, string? term, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves what was typed or picked: <c>Display Name (DOMAIN\name)</c> as offered by <see cref="SearchAsync"/>, a sign-in
    /// name, or a display name that matches exactly one active user. <c>null</c> when nothing (or more than one) matches.
    /// </summary>
    /// <remarks>Authorized against the site of <paramref name="deskId"/>, read from the database.</remarks>
    Task<BookingUserOption?> ResolveAsync(Guid deskId, string? text, CancellationToken cancellationToken = default);
}

/// <summary>A user that can be booked for. <see cref="Text"/> is the value shown in and posted from the picker.</summary>
public sealed record BookingUserOption(Guid Id, string DisplayName, string DomainUsername)
{
    public string Text => $"{DisplayName} ({DomainUsername})";
}

/// <inheritdoc cref="IBookingUserLookup"/>
public sealed class BookingUserLookup(IAppDbContext db, IAccessScope scope) : IBookingUserLookup
{
    public const int MaxResults = 10;

    /// <summary>Shorter terms return nothing (avoids listing the whole directory).</summary>
    public const int MinTermLength = 2;

    public async Task<IReadOnlyList<BookingUserOption>> SearchAsync(Guid siteId, string? term, CancellationToken cancellationToken = default)
    {
        var trimmed = term?.Trim();
        if (!scope.CanBookForOthers(siteId) || trimmed is null || trimmed.Length < MinTermLength)
        {
            return [];
        }

        // ToUpper on both sides keeps the match case-insensitive on every provider (ADR-019).
        var upper = trimmed.ToUpperInvariant();
        return await Candidates(siteId)
            .Where(u => u.DisplayName.ToUpper().Contains(upper) || u.NormalizedDomainUsername.Contains(upper))
            .OrderBy(u => u.DisplayName).ThenBy(u => u.DomainUsername)
            .Take(MaxResults)
            .Select(u => new BookingUserOption(u.Id, u.DisplayName, u.DomainUsername))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<BookingUserOption?> ResolveAsync(Guid deskId, string? text, CancellationToken cancellationToken = default)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        var siteId = await db.Desks.AsNoTracking()
            .Where(d => d.Id == deskId)
            .Select(d => (Guid?)d.SiteId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (siteId is not { } site || !scope.CanBookForOthers(site))
        {
            return null;
        }

        // "Display Name (DOMAIN\name)" → the sign-in name in the last parentheses.
        var username = trimmed;
        var open = trimmed.LastIndexOf('(');
        if (open >= 0 && trimmed.EndsWith(')'))
        {
            username = trimmed[(open + 1)..^1].Trim();
        }

        var normalized = User.NormalizeUsername(username);
        var byUsername = await Candidates(site)
            .Where(u => u.NormalizedDomainUsername == normalized)
            .Select(u => new BookingUserOption(u.Id, u.DisplayName, u.DomainUsername))
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        if (byUsername is not null)
        {
            return byUsername;
        }

        var upper = trimmed.ToUpperInvariant();
        var byName = await Candidates(site)
            .Where(u => u.DisplayName.ToUpper() == upper)
            .Select(u => new BookingUserOption(u.Id, u.DisplayName, u.DomainUsername))
            .Take(2)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return byName.Count == 1 ? byName[0] : null;
    }

    /// <summary>Active users the current user may book for on the site: everyone for managers, team members for Group Managers.</summary>
    private IQueryable<User> Candidates(Guid siteId)
    {
        var users = db.Users.AsNoTracking().Where(u => u.IsActive);
        if (scope.CanManageBookings(siteId))
        {
            return users;
        }

        List<Guid> members = scope.TeamMemberIds.TryGetValue(siteId, out var ids) ? [.. ids] : [];
        return users.Where(u => members.Contains(u.Id));
    }
}
