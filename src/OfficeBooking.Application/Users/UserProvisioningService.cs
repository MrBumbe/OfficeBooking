using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Users;

/// <inheritdoc cref="IUserProvisioningService"/>
public sealed class UserProvisioningService(
    IAppDbContext db,
    IDirectoryService directory,
    IClock clock,
    IOptions<UserIdentityOptions> options,
    ILogger<UserProvisioningService> logger) : IUserProvisioningService
{
    public async Task<ProvisionedUser> EnsureUserAsync(SignedInIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        using var scope = logger.BeginScope(new Dictionary<string, object> { ["Module"] = "Identity", ["Action"] = "ProvisionUser" });

        var sid = identity.ObjectSid.Trim().ToUpperInvariant();
        var now = clock.UtcNow;
        var user = await db.Users.SingleOrDefaultAsync(u => u.ObjectSid == sid, cancellationToken).ConfigureAwait(false);

        if (user is null)
        {
            var entry = await directory.FindBySidAsync(sid, cancellationToken).ConfigureAwait(false);
            user = User.Create(sid, identity.DomainUsername, entry?.DisplayName, entry?.Email, entry?.Office, now);
            db.Users.Add(user);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            if (entry is null)
            {
                logger.LogWarning("Provisioned user {Username} without directory data (not found in directory or directory unavailable)", user.DomainUsername);
            }
            else
            {
                logger.LogInformation("Provisioned new user {Username}", user.DomainUsername);
            }

            return ToResult(user);
        }

        var refreshDue = now - user.DirectorySyncedAt >= options.Value.DirectoryRefreshInterval;
        var refreshed = refreshDue ? await directory.FindBySidAsync(sid, cancellationToken).ConfigureAwait(false) : null;
        if (refreshed is not null)
        {
            user.UpdateFromDirectory(identity.DomainUsername, refreshed.DisplayName, refreshed.Email, refreshed.Office, now);
        }
        else if (!string.Equals(user.DomainUsername, identity.DomainUsername, StringComparison.Ordinal))
        {
            // Account renamed, no fresh directory data: take the new sign-in name, keep the other attributes.
            // A display name that was only the old username falls back to the new one.
            var displayName = user.DisplayName == user.DomainUsername ? null : user.DisplayName;
            user.UpdateFromDirectory(identity.DomainUsername, displayName, user.Email, user.AdOffice, user.DirectorySyncedAt);
        }

        user.RecordSeen(now);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        if (!user.IsActive)
        {
            logger.LogWarning("Deactivated user {Username} signed in and is denied access", user.DomainUsername);
        }

        return ToResult(user);
    }

    private static ProvisionedUser ToResult(User user) =>
        new(user.Id, user.ObjectSid, user.DomainUsername, user.DisplayName, user.IsActive);
}
