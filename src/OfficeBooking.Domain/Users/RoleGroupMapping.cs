using OfficeBooking.Domain.Common;

namespace OfficeBooking.Domain.Users;

/// <summary>
/// Grants every member of an AD security group an administrative role (ADR-025 / ADR-032): Global Admin (no site) or
/// Site Admin / Site Manager of one site. Managed in the GUI; groups from server configuration are not stored here.
/// </summary>
public sealed class RoleGroupMapping : AuditableEntity, IAudited
{
    /// <summary>sAMAccountName is at most 256 characters (plus an optional <c>DOMAIN\</c> prefix).</summary>
    public const int GroupNameMaxLength = 256;

    /// <summary>Characters AD does not allow in a group's sAMAccountName (the domain separator is handled separately).</summary>
    private static readonly char[] InvalidGroupNameChars = ['"', '/', '[', ']', ':', ';', '|', '=', ',', '+', '*', '?', '<', '>', '@'];

    private RoleGroupMapping()
    {
        GroupName = null!;
        NormalizedGroupName = null!;
    }

    /// <summary>Group name as entered (sAMAccountName, optionally <c>DOMAIN\group</c>).</summary>
    public string GroupName { get; private set; }

    /// <summary>Upper-case sAMAccountName without domain prefix – what membership checks compare against.</summary>
    public string NormalizedGroupName { get; private set; }

    public AppRole Role { get; private set; }

    /// <summary>Site for the site roles; <c>null</c> for <see cref="AppRole.GlobalAdmin"/>.</summary>
    public Guid? SiteId { get; private set; }

    public static RoleGroupMapping ForGlobalAdmin(string groupName) => Create(groupName, AppRole.GlobalAdmin, null);

    /// <summary>Maps a group to Site Admin, Site Manager or Power User of <paramref name="siteId"/>.</summary>
    public static RoleGroupMapping ForSite(string groupName, AppRole role, Guid siteId)
    {
        if (!role.IsSiteRole())
        {
            throw new DomainValidationException("Role.Invalid", $"{role} is not a site role.");
        }

        return Create(groupName, role, Guard.NotEmpty(siteId, nameof(SiteId)));
    }

    /// <summary>
    /// Upper-case group name without a <c>DOMAIN\</c> prefix (the directory returns plain sAMAccountNames).
    /// </summary>
    public static string NormalizeGroupName(string groupName)
    {
        ArgumentNullException.ThrowIfNull(groupName);
        var trimmed = groupName.Trim();
        var separator = trimmed.LastIndexOf('\\');
        return (separator >= 0 ? trimmed[(separator + 1)..] : trimmed).Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Validates an AD group name as entered (also used by site access grants, ADR-046) and returns it trimmed together
    /// with its normalized form.
    /// </summary>
    public static (string Name, string Normalized) ValidateGroupName(string? groupName)
    {
        var name = Guard.Required(groupName, nameof(GroupName), GroupNameMaxLength);
        var normalized = NormalizeGroupName(name);
        if (normalized.Length == 0
            || normalized.IndexOfAny(InvalidGroupNameChars) >= 0
            || name.Count(c => c == '\\') > 1
            || name.StartsWith('\\'))
        {
            throw new DomainValidationException(
                "GroupName.Invalid",
                "Enter the group's account name (pre-Windows 2000 name), optionally as DOMAIN\\group.");
        }

        return (name, normalized);
    }

    private static RoleGroupMapping Create(string groupName, AppRole role, Guid? siteId)
    {
        var (name, normalized) = ValidateGroupName(groupName);
        return new RoleGroupMapping { GroupName = name, NormalizedGroupName = normalized, Role = role, SiteId = siteId };
    }
}
