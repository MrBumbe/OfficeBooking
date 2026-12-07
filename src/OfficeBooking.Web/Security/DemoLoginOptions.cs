using System.Text.RegularExpressions;

namespace OfficeBooking.Web.Security;

/// <summary>Names used by the temporary demo login for the external PoC test (ADR-023, ADR-044).</summary>
public static class DemoLoginDefaults
{
    public const string AuthenticationScheme = "DemoLogin";

    /// <summary>Authentication cookie of a demo session.</summary>
    public const string CookieName = "ob.demo-auth";

    /// <summary>Login page (also the cookie scheme's login/logout path).</summary>
    public const string LoginPath = "/templogin";

    /// <summary>Rate limiter policy of the login POST.</summary>
    public const string RateLimitPolicy = "demo-login";

    /// <summary>Fictional domain of the demo principals (<c>DEMO\name</c>) – never an AD domain.</summary>
    public const string Domain = "DEMO";
}

/// <summary>
/// Settings for the demo login (section <c>DemoLogin</c>). Off by default; on a server it lives in the optional
/// <c>appsettings.DemoLogin.json</c> next to the server settings file (<see cref="ServerSettings"/>).
/// </summary>
public sealed partial class DemoLoginOptions
{
    public const string SectionName = "DemoLogin";

    /// <summary>Minimum PBKDF2 iteration count accepted for an account's password hash.</summary>
    public const int MinimumIterations = 100_000;

    public bool Enabled { get; set; }

    /// <summary>End of the demo period (required when enabled). Logins and existing sessions stop at this instant.</summary>
    public DateTimeOffset? ExpiresAt { get; set; }

    /// <summary>
    /// Host names the demo login answers on, e.g. <c>officebooking-demo.company.example</c> or <c>*.trycloudflare.com</c>
    /// (a leading <c>*.</c> matches any sub-domain). Every other host keeps Windows authentication only.
    /// </summary>
    public IList<string> Hosts { get; } = [];

    public IList<DemoLoginAccount> Accounts { get; } = [];

    /// <summary>Sliding lifetime of a demo session (never beyond <see cref="ExpiresAt"/>).</summary>
    public TimeSpan SessionDuration { get; set; } = TimeSpan.FromHours(8);

    /// <summary>Login POSTs allowed per client IP and <see cref="AttemptWindow"/>.</summary>
    public int LoginAttemptsPerWindow { get; set; } = 10;

    public TimeSpan AttemptWindow { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// This process serves only the demo tunnel's own IIS site (anonymous authentication only – ADR-069, T36h):
    /// Windows authentication is not registered at all (IIS refuses the Negotiate handler on a site without Windows
    /// authentication), every request is a demo request, and other hosts get 404 (except <c>/health</c>). Set by
    /// <c>deploy/DemoTunnel.ps1</c> as an environment variable of the demo app pool; independent of <see cref="Enabled"/>
    /// (disabled demo login = the dedicated site answers 404 everywhere).
    /// </summary>
    public bool DedicatedSite { get; set; }

    /// <summary>Configuration key of <see cref="DedicatedSite"/>.</summary>
    public const string DedicatedSiteKey = SectionName + ":" + nameof(DedicatedSite);

    /// <summary>Whether <paramref name="host"/> (without port) is one of the configured demo hosts.</summary>
    public bool MatchesHost(string? host)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        foreach (var pattern in Hosts)
        {
            if (pattern.StartsWith("*.", StringComparison.Ordinal))
            {
                var suffix = pattern[1..]; // ".trycloudflare.com"
                if (host.Length > suffix.Length && host.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(host, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Configuration errors (empty when valid or disabled). The app refuses to start with any.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!Enabled)
        {
            return errors;
        }

        if (ExpiresAt is null)
        {
            errors.Add("'ExpiresAt' is required.");
        }

        if (Hosts.Count == 0)
        {
            errors.Add("'Hosts' needs at least one host name.");
        }

        errors.AddRange(Hosts.Where(h => !HostPattern().IsMatch(h ?? string.Empty)).Select(h => $"Host '{h}' is not a host name or '*.domain.tld' pattern."));

        if (Accounts.Count == 0)
        {
            errors.Add("'Accounts' needs at least one account.");
        }

        foreach (var account in Accounts)
        {
            var name = account.Username ?? string.Empty;
            if (!UsernamePattern().IsMatch(name))
            {
                errors.Add($"Account '{name}': username must be 2-32 characters a-z, 0-9, '.', '-' or '_'.");
            }

            if (string.IsNullOrWhiteSpace(account.DisplayName) || account.DisplayName.Length > 100)
            {
                errors.Add($"Account '{name}': 'DisplayName' is required (max 100 characters).");
            }

            if (!SidPattern().IsMatch(account.Sid ?? string.Empty))
            {
                errors.Add($"Account '{name}': 'Sid' must look like S-1-5-21-<n>-<n>-<n>-<rid>.");
            }

            if (!DemoLoginPasswordHasher.TryParse(account.PasswordHash, out var iterations, out _, out _) || iterations < MinimumIterations)
            {
                errors.Add($"Account '{name}': 'PasswordHash' is not a PBKDF2-SHA256 hash with at least {MinimumIterations} iterations.");
            }
        }

        errors.AddRange(Accounts.GroupBy(a => a.Username, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => $"Username '{g.Key}' is used twice."));
        errors.AddRange(Accounts.GroupBy(a => a.Sid, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => $"SID '{g.Key}' is used twice."));

        if (SessionDuration <= TimeSpan.Zero || LoginAttemptsPerWindow < 1 || AttemptWindow <= TimeSpan.Zero)
        {
            errors.Add("'SessionDuration', 'LoginAttemptsPerWindow' and 'AttemptWindow' must be positive.");
        }

        return errors;
    }

    // host.domain.tld, or *.domain.tld (at least two labels after the wildcard – never "*" or "*.com").
    [GeneratedRegex(@"^(\*\.)?([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]*[a-z0-9]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{1,31}$", RegexOptions.CultureInvariant)]
    private static partial Regex UsernamePattern();

    [GeneratedRegex(@"^S-1-5-21-\d{1,10}-\d{1,10}-\d{1,10}-\d{1,10}$", RegexOptions.CultureInvariant)]
    private static partial Regex SidPattern();
}

/// <summary>A local demo account – not an AD account; its password is never checked against the directory.</summary>
public sealed class DemoLoginAccount
{
    /// <summary>Sign-in name (lower case); the principal becomes <c>DEMO\username</c>.</summary>
    public string Username { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    /// <summary><c>PBKDF2-SHA256$iterations$salt$hash</c> (Base64) – see <c>deploy/New-DemoLoginAccount.ps1</c>.</summary>
    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>Fictional SID the account is provisioned under (the stable user key, ADR-008).</summary>
    public string Sid { get; set; } = string.Empty;

    /// <summary>Name of the principal: <c>DEMO\username</c>.</summary>
    public string PrincipalName => DemoLoginDefaults.Domain + "\\" + Username;
}
