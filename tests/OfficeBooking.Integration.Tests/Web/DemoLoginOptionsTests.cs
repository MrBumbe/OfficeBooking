using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Demo login host matching, configuration validation and password hashes (T17c, ADR-044).</summary>
[Trait("Category", "Unit")]
public sealed class DemoLoginOptionsTests
{
    [Theory]
    [InlineData("abc-def.trycloudflare.com", true)]
    [InlineData("ABC.TryCloudflare.com", true)]
    [InlineData("a.b.trycloudflare.com", true)]
    [InlineData("trycloudflare.com", false)]
    [InlineData("eviltrycloudflare.com", false)]
    [InlineData("trycloudflare.com.evil.example", false)]
    [InlineData("demo.company.example", true)]
    [InlineData("x.demo.company.example", false)]
    [InlineData("officebooking.company.example", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MatchesHost(string? host, bool expected)
    {
        var options = Valid();
        options.Hosts.Add("*.trycloudflare.com");
        options.Hosts.Add("demo.company.example");

        Assert.Equal(expected, options.MatchesHost(host));
    }

    [Fact]
    public void Disabled_MatchesNoHost_AndIsAlwaysValid()
    {
        var options = new DemoLoginOptions { Enabled = false };
        options.Hosts.Add("*");

        Assert.False(options.MatchesHost("anything.example"));
        Assert.Empty(options.Validate());
    }

    [Fact]
    public void ValidConfiguration_HasNoErrors()
    {
        var options = Valid();
        options.Hosts.Add("*.trycloudflare.com");

        Assert.Empty(options.Validate());
    }

    [Fact]
    public void DuplicateUsernamesAndSids_AreErrors()
    {
        var options = Valid();
        options.Hosts.Add("demo.company.example");
        options.Accounts.Add(Account("demo.user", "S-1-5-21-1-2-3-1001"));

        var errors = options.Validate();

        Assert.Contains(errors, e => e.Contains("used twice", StringComparison.Ordinal) && e.Contains("demo.user", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("used twice", StringComparison.Ordinal) && e.Contains("S-1-5-21-1-2-3-1001", StringComparison.Ordinal));
    }

    [Fact]
    public void WeakHash_IsAnError()
    {
        var options = Valid();
        options.Hosts.Add("demo.company.example");
        options.Accounts[0].PasswordHash = DemoLoginPasswordHasher.Hash("pw", 1000);

        Assert.Contains(options.Validate(), e => e.Contains("PasswordHash", StringComparison.Ordinal));
    }

    [Fact]
    public void Hash_VerifiesOnlyTheRightPassword_AndSaltsEachHash()
    {
        var first = DemoLoginPasswordHasher.Hash("s3cret!", DemoLoginOptions.MinimumIterations);
        var second = DemoLoginPasswordHasher.Hash("s3cret!", DemoLoginOptions.MinimumIterations);

        Assert.StartsWith("PBKDF2-SHA256$100000$", first, StringComparison.Ordinal);
        Assert.NotEqual(first, second);
        Assert.True(DemoLoginPasswordHasher.Verify("s3cret!", first));
        Assert.False(DemoLoginPasswordHasher.Verify("s3cret", first));
        Assert.False(DemoLoginPasswordHasher.Verify("S3cret!", first));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("PBKDF2-SHA256$abc$AAAA$AAAA")]
    [InlineData("PBKDF2-SHA1$100000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
    [InlineData("PBKDF2-SHA256$100000$not-base64$not-base64")]
    [InlineData("PBKDF2-SHA256$100000$AAAA$AAAA")] // too short
    public void MalformedHash_NeverVerifies(string? hash) =>
        Assert.False(DemoLoginPasswordHasher.Verify("anything", hash));

    [Fact]
    public void KnownVector_FromInstallScriptFormat_Verifies()
    {
        // Same algorithm as deploy/New-DemoLoginAccount.ps1 (Rfc2898DeriveBytes, SHA256, 32-byte key, 16-byte salt).
        var salt = new byte[16];
        var key = System.Security.Cryptography.Rfc2898DeriveBytes.Pbkdf2("pw"u8, salt, 100_000, System.Security.Cryptography.HashAlgorithmName.SHA256, 32);
        var encoded = $"PBKDF2-SHA256$100000${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";

        Assert.True(DemoLoginPasswordHasher.Verify("pw", encoded));
    }

    /// <summary>PT-014: an unknown username costs as much as a real account, so timing does not reveal which exist.</summary>
    [Theory]
    [InlineData(new[] { 100_000 }, 100_000)]
    [InlineData(new[] { 600_000 }, 600_000)]
    [InlineData(new[] { 100_000, 700_000, 600_000 }, 700_000)]
    [InlineData(new int[0], DemoLoginOptions.MinimumIterations)]
    public void DummyHash_CostsAsMuchAsTheMostExpensiveAccount(int[] accountIterations, int expected)
    {
        var options = Valid();
        options.Accounts.Clear();
        for (var i = 0; i < accountIterations.Length; i++)
        {
            var account = Account($"demo.user{i}", $"S-1-5-21-1-2-3-{1001 + i}");
            account.PasswordHash = DemoLoginPasswordHasher.Hash("pw", accountIterations[i]);
            options.Accounts.Add(account);
        }

        var gate = new DemoLoginGate(Microsoft.Extensions.Options.Options.Create(options), new Fixtures.FakeClock(DateTimeOffset.UtcNow));

        Assert.True(DemoLoginPasswordHasher.TryParse(gate.DummyHash, out var iterations, out _, out _));
        Assert.Equal(expected, iterations);
        Assert.Null(gate.CheckCredentials("nobody", "pw"));
    }

    private static DemoLoginOptions Valid()
    {
        var options = new DemoLoginOptions { Enabled = true, ExpiresAt = DateTimeOffset.UtcNow.AddDays(1) };
        options.Accounts.Add(Account("demo.user", "S-1-5-21-1-2-3-1001"));
        return options;
    }

    private static DemoLoginAccount Account(string username, string sid) => new()
    {
        Username = username,
        DisplayName = "Demo User",
        Sid = sid,
        PasswordHash = DemoLoginPasswordHasher.Hash("pw", DemoLoginOptions.MinimumIterations),
    };
}
