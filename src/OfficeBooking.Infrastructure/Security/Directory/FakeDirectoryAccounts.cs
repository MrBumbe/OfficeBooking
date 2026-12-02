namespace OfficeBooking.Infrastructure.Security.Directory;

/// <summary>A fictional directory account (development/test only).</summary>
/// <param name="ObjectSid">Fake SID – never a real one.</param>
/// <param name="Name">Username without domain.</param>
/// <param name="DisplayName">AD display name.</param>
/// <param name="Office">AD office (physicalDeliveryOfficeName).</param>
/// <param name="HomeSiteCode">Seeded home site, or <c>null</c> for an account that is <b>not</b> seeded (first sign-in tests).</param>
/// <param name="Groups">Security group names.</param>
internal sealed record FakeDirectoryAccount(
    string ObjectSid,
    string Name,
    string DisplayName,
    string? Office,
    string? HomeSiteCode,
    IReadOnlyList<string> Groups)
{
    public string DomainUsername => $"{FakeDirectoryAccounts.Domain}\\{Name}";

    public string Email => $"{Name}@company.example";
}

/// <summary>
/// The fictional accounts shared by <see cref="FakeDirectoryService"/> and the dev data seeder, so seeded users and the
/// fake directory agree on SIDs and attributes.
/// </summary>
internal static class FakeDirectoryAccounts
{
    /// <summary>Placeholder domain (never a real domain).</summary>
    public const string Domain = "DOMAIN";

    /// <summary>Fictional AD group for global administrators (used from T07).</summary>
    public const string GlobalAdminGroup = "OB-GlobalAdmins";

    /// <summary>Fictional group for Site Admins of Site Alpha (no members; for GUI group mappings).</summary>
    public const string AlphaAdminsGroup = "OB-Alpha-Admins";

    /// <summary>Fictional facilities group of Site Alpha – <c>test.user2</c> is a member (Site Manager tests).</summary>
    public const string AlphaFacilitiesGroup = "OB-Alpha-Facilities";

    /// <summary>Fictional staff group of Site Alpha – may book there (site access grant, T17k).</summary>
    public const string AlphaStaffGroup = "OB-Alpha-Staff";

    /// <summary>Fictional staff group of Site Beta – may book there (site access grant, T17k).</summary>
    public const string BetaStaffGroup = "OB-Beta-Staff";

    /// <summary>Every user is a member, as in Active Directory (the primary group).</summary>
    public const string DomainUsersGroup = "Domain Users";

    /// <summary>Every group of the fake directory, including groups without members.</summary>
    public static readonly IReadOnlyList<string> Groups =
        [GlobalAdminGroup, AlphaAdminsGroup, AlphaFacilitiesGroup, AlphaStaffGroup, BetaStaffGroup, DomainUsersGroup];

    private const string SidPrefix = "S-1-5-21-1000000000-2000000000-3000000000-";

    public static readonly IReadOnlyList<FakeDirectoryAccount> All =
    [
        new(SidPrefix + "1001", "test.user1", "Test User One", "Site Alpha", "ALPHA", [AlphaStaffGroup]),
        new(SidPrefix + "1002", "test.user2", "Test User Two", "Site Alpha", "ALPHA", [AlphaFacilitiesGroup, AlphaStaffGroup]),
        new(SidPrefix + "1003", "test.user3", "Test User Three", "Site Beta", "BETA", [BetaStaffGroup]),
        new(SidPrefix + "1004", "test.siteadmin.alpha", "Test Site Admin Alpha", "Site Alpha", "ALPHA", [AlphaStaffGroup]),
        new(SidPrefix + "1005", "test.siteadmin.beta", "Test Site Admin Beta", "Site Beta", "BETA", [BetaStaffGroup]),
        new(SidPrefix + "1006", "test.globaladmin", "Test Global Admin", "Site Alpha", "ALPHA", [GlobalAdminGroup, AlphaStaffGroup]),
        // In the directory but not seeded: signs in for the first time.
        new(SidPrefix + "1007", "test.newhire", "Test New Hire", "Site Beta", null, [BetaStaffGroup]),
    ];

    public static IEnumerable<FakeDirectoryAccount> Seeded => All.Where(a => a.HomeSiteCode is not null);

    /// <summary>
    /// Generated accounts of the scale data set (T25, <c>scripts/perf/seed-large.sql</c>): <c>perf.user0001</c>… with SID
    /// suffix 200000 + n, home site <c>PERF1</c>…<c>PERF5</c> round robin and the site's group <c>OB-Perf-PERFn-Staff</c>.
    /// Not seeded by the dev seeder – the perf script inserts the matching users.
    /// </summary>
    public static IEnumerable<FakeDirectoryAccount> Generated(int count) =>
        Enumerable.Range(1, Math.Max(0, count)).Select(i =>
        {
            var site = "PERF" + (((i - 1) % 5) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var number = i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            return new FakeDirectoryAccount(
                SidPrefix + (200000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture),
                "perf.user" + number,
                "Perf User " + number,
                "Perf Site " + site[4..],
                null,
                ["OB-Perf-" + site + "-Staff"]);
        });
}
