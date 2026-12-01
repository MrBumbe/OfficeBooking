using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Users;

/// <summary>
/// A team on one site, owned by its Group Manager (T27, ADR-053). The Group Manager books for the team's members and
/// guests, cancels/moves their bookings and sees their names. Group Manager is a team ownership, not a site role: it
/// combines with any site role, and one person may own several teams on a site (each team has exactly one manager).
/// Members are users and/or AD groups (<see cref="TeamMember"/>); a person may be in several teams.
/// </summary>
public sealed class Team : AuditableEntity, IAudited
{
    public const int NameMaxLength = 100;

    private Team()
    {
    }

    public Guid SiteId { get; private set; }

    /// <summary>The Group Manager (an active user who signed in once).</summary>
    public Guid ManagerUserId { get; private set; }

    /// <summary>Optional name; UIs fall back to "Team of {manager}".</summary>
    public string? Name { get; private set; }

    public static Team Create(Guid siteId, Guid managerUserId, string? name) => new()
    {
        SiteId = Guard.NotEmpty(siteId, nameof(SiteId)),
        ManagerUserId = Guard.NotEmpty(managerUserId, "GroupManager"),
        Name = Guard.Optional(name, nameof(Name), NameMaxLength),
    };

    public void Rename(string? name) => Name = Guard.Optional(name, nameof(Name), NameMaxLength);

    public void ChangeManager(Guid managerUserId) => ManagerUserId = Guard.NotEmpty(managerUserId, "GroupManager");

    /// <summary>Name shown in lists: the team's name, or "Team of {manager}" when it has none.</summary>
    public static string DisplayName(string? name, string managerName) => name ?? $"Team of {managerName}";
}

/// <summary>
/// A member of a <see cref="Team"/>: one user, or an AD security group whose members (users who signed in once) belong to
/// the team. <see cref="SiteId"/> repeats the team's site (a team never changes site) so audit entries are scoped
/// without a lookup.
/// </summary>
public sealed class TeamMember : AuditableEntity, IAudited
{
    private TeamMember()
    {
    }

    public Guid TeamId { get; private set; }

    public Guid SiteId { get; private set; }

    /// <summary>The user for a user member; <c>null</c> for a group member.</summary>
    public Guid? UserId { get; private set; }

    /// <summary>Group name as entered (sAMAccountName, optionally <c>DOMAIN\group</c>); <c>null</c> for a user member.</summary>
    public string? GroupName { get; private set; }

    /// <summary>Upper-case group name without domain prefix (see <see cref="RoleGroupMapping.NormalizeGroupName"/>).</summary>
    public string? NormalizedGroupName { get; private set; }

    public bool IsGroup => NormalizedGroupName is not null;

    public static TeamMember ForUser(Team team, Guid userId)
    {
        ArgumentNullException.ThrowIfNull(team);
        return new()
        {
            TeamId = team.Id,
            SiteId = team.SiteId,
            UserId = Guard.NotEmpty(userId, nameof(UserId)),
        };
    }

    public static TeamMember ForGroup(Team team, string groupName)
    {
        ArgumentNullException.ThrowIfNull(team);
        var (name, normalized) = RoleGroupMapping.ValidateGroupName(groupName);
        return new()
        {
            TeamId = team.Id,
            SiteId = team.SiteId,
            GroupName = name,
            NormalizedGroupName = normalized,
        };
    }
}
