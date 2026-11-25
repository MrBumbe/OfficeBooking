using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;

namespace OfficeBooking.Application.Users;

/// <summary>What the profile page shows about the signed-in user.</summary>
public sealed record UserProfile(
    string DomainUsername,
    string DisplayName,
    string? Email,
    string? HomeSiteName,
    string? DirectoryOffice,
    DateTimeOffset LastSeenAt,
    DateTimeOffset DirectorySyncedAt);

/// <summary>Minimal identity data of an existing user (for development impersonation).</summary>
public sealed record UserIdentitySummary(string ObjectSid, string DomainUsername, string DisplayName, bool IsActive);

/// <summary>Read-side queries about users.</summary>
public interface IUserQueries
{
    Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Finds a user by <c>DOMAIN\name</c> (case-insensitive).</summary>
    Task<UserIdentitySummary?> FindByUsernameAsync(string domainUsername, CancellationToken cancellationToken = default);

    /// <summary>Active users ordered by username (at most <paramref name="take"/>).</summary>
    Task<IReadOnlyList<UserIdentitySummary>> ListActiveAsync(int take, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IUserQueries"/>
public sealed class UserQueries(IAppDbContext db) : IUserQueries
{
    public async Task<UserProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserProfile(
                u.DomainUsername,
                u.DisplayName,
                u.Email,
                db.Sites.Where(s => s.Id == u.HomeSiteId).Select(s => s.Name).FirstOrDefault(),
                u.AdOffice,
                u.LastSeenAt,
                u.DirectorySyncedAt))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<UserIdentitySummary?> FindByUsernameAsync(string domainUsername, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domainUsername);
        var normalized = Domain.Users.User.NormalizeUsername(domainUsername);
        return await db.Users.AsNoTracking()
            .Where(u => u.NormalizedDomainUsername == normalized)
            .Select(u => new UserIdentitySummary(u.ObjectSid, u.DomainUsername, u.DisplayName, u.IsActive))
            .SingleOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UserIdentitySummary>> ListActiveAsync(int take, CancellationToken cancellationToken = default) =>
        await db.Users.AsNoTracking()
            .Where(u => u.IsActive)
            .OrderBy(u => u.NormalizedDomainUsername)
            .Take(take)
            .Select(u => new UserIdentitySummary(u.ObjectSid, u.DomainUsername, u.DisplayName, u.IsActive))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
}
