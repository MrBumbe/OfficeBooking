namespace OfficeBooking.Application.Common.Security;

/// <summary>Configuration of administrative roles (section <c>Authorization</c>, ADR-007 / ADR-024).</summary>
public sealed class AdminAccessOptions
{
    public const string SectionName = "Authorization";

    /// <summary>
    /// AD security groups (sAMAccountName, optionally <c>DOMAIN\group</c>) whose members are Global Admins.
    /// Empty = no directory group lookup at all.
    /// </summary>
    public IList<string> GlobalAdminGroups { get; } = [];

    /// <summary>
    /// <c>DOMAIN\name</c> accounts that are Global Admin <b>only while no active user holds a Global Admin assignment in
    /// the database</b> (first run of a fresh installation). Remove the entries once a permanent admin is assigned.
    /// </summary>
    public IList<string> BootstrapGlobalAdmins { get; } = [];
}
