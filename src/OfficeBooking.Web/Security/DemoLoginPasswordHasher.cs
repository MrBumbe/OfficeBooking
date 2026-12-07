using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace OfficeBooking.Web.Security;

/// <summary>
/// PBKDF2-HMAC-SHA256 password hashes for the demo accounts: <c>PBKDF2-SHA256$iterations$salt$hash</c> (salt and hash
/// Base64). The same format is produced by <c>deploy/New-DemoLoginAccount.ps1</c>.
/// </summary>
public static class DemoLoginPasswordHasher
{
    public const string Prefix = "PBKDF2-SHA256";

    public const int DefaultIterations = 600_000;

    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static string Hash(string password, int iterations = DefaultIterations)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        return string.Join('$', Prefix, iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }

    /// <summary>Constant-time check of <paramref name="password"/> against <paramref name="encodedHash"/>; <c>false</c> for malformed hashes.</summary>
    public static bool Verify(string password, string? encodedHash)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (!TryParse(encodedHash, out var iterations, out var salt, out var expected))
        {
            return false;
        }

        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>
    /// A hash to verify for unknown usernames so the response time does not reveal which accounts exist (PT-014): it
    /// costs as much as the most expensive configured account (at least <see cref="DemoLoginOptions.MinimumIterations"/>).
    /// </summary>
    public static string CreateDummyHash(IEnumerable<string?> accountHashes)
    {
        ArgumentNullException.ThrowIfNull(accountHashes);
        var iterations = DemoLoginOptions.MinimumIterations;
        foreach (var hash in accountHashes)
        {
            if (TryParse(hash, out var accountIterations, out _, out _))
            {
                iterations = Math.Max(iterations, accountIterations);
            }
        }

        return Hash("not-a-real-password", iterations);
    }

    public static bool TryParse(string? encodedHash, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = [];
        hash = [];
        var parts = (encodedHash ?? string.Empty).Split('$');
        if (parts.Length != 4 || parts[0] != Prefix
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1)
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length >= SaltBytes && hash.Length >= HashBytes;
    }
}
