using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Web;

/// <summary>Admin: booking policies (T12) – role/scope rules (allowed + forbidden), validation, concurrency, audit, effect on validation.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PolicyAdminTests(PostgresWebApplicationFactory factory)
{
    private const string User = "DOMAIN\\test.user1";
    private const string SiteAdminAlpha = "DOMAIN\\test.siteadmin.alpha";
    private const string GlobalAdmin = "DOMAIN\\test.globaladmin";

    // ---- overview -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Overview_IsForbiddenForRegularUser()
    {
        using var client = new PageClient(factory, User);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/Admin/Policies")).Status);
    }

    [Fact]
    public async Task Overview_SiteAdminSeesOwnSitesOnly_AndCannotEditGlobal()
    {
        using var client = new PageClient(factory, SiteAdminAlpha);

        var html = await client.GetPageAsync("/Admin/Policies");

        Assert.Contains(">Site Alpha<", html, StringComparison.Ordinal);
        Assert.DoesNotContain(">Site Beta<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"global-policy\"", html, StringComparison.Ordinal);       // read-only summary
        Assert.DoesNotContain("data-testid=\"global-policy-edit\"", html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Overview_GlobalAdminSeesAllSitesWithPolicySource()
    {
        using var client = new PageClient(factory, GlobalAdmin);

        var html = await client.GetPageAsync("/Admin/Policies");

        Assert.Contains(">Site Alpha<", html, StringComparison.Ordinal);
        Assert.Contains(">Site Beta<", html, StringComparison.Ordinal); // seeded with its own policy
        Assert.Contains(">Site policy<", html, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"global-policy-edit\"", html, StringComparison.Ordinal);
    }

    // ---- global default (Global Admin only) -------------------------------------------------------------------------

    [Fact]
    public async Task GlobalPolicy_IsForbiddenForSiteAdmin()
    {
        using var client = new PageClient(factory, SiteAdminAlpha);
        var tokenSource = await client.GetPageAsync($"/Admin/Policies/Site/{await AlphaIdAsync()}"); // a page with a form
        var before = await GlobalSettingsAsync();

        var (getStatus, _) = await client.GetAsync("/Admin/Policies/Global");
        var post = await client.PostAsync("/Admin/Policies/Global", tokenSource, [.. Fields(maxDaysAhead: "99"), ("RowVersion", "1")]);

        Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Equal(before, await GlobalSettingsAsync());
    }

    [Fact]
    public async Task GlobalPolicy_GlobalAdminSaves_AuditedAndUsedBySitesWithoutOwnPolicy()
    {
        var original = await GlobalSettingsAsync();
        var siteId = await NewSiteAsync();
        using var client = new PageClient(factory, GlobalAdmin);
        try
        {
            var form = await client.GetPageAsync("/Admin/Policies/Global");
            Assert.Contains("data-testid=\"global-usage\"", form, StringComparison.Ordinal);

            var post = await client.PostAsync("/Admin/Policies/Global", form,
                [.. Fields(maxDaysAhead: "21", cutoff: "30"), ("RowVersion", PageClient.RowVersionIn(form))]);

            Assert.Equal(HttpStatusCode.Redirect, post.Status);
            Assert.Equal("/Admin/Policies", post.Location);
            var saved = await GlobalSettingsAsync();
            Assert.Equal(21, saved.MaxDaysAhead);
            Assert.Equal(TimeSpan.FromMinutes(30), saved.CancellationCutoff);

            var effective = await EffectiveAsync(siteId);
            Assert.Equal(PolicySource.GlobalDefault, effective.Source);
            Assert.Equal(21, effective.Policy.MaxDaysAhead);

            var audit = (await AuditAsync(await GlobalIdAsync())).Last();
            Assert.Equal(AuditActions.Modified, audit.Action);
            Assert.Null(audit.SiteId);
            Assert.Equal(GlobalAdmin, audit.Username);
            Assert.Contains("MaxDaysAhead", audit.NewValues, StringComparison.Ordinal);
        }
        finally
        {
            await RestoreGlobalAsync(original);
        }
    }

    // ---- site policy ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SitePolicy_SiteAdminCreatesOwnPolicy_AuditedAndChangesBookingValidation()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var date = await WorkdayAtLeastDaysAheadAsync(siteId, 5);

        // Before: the global default (14 days ahead) allows the date.
        var before = await EffectiveAsync(siteId);
        Assert.Equal(PolicySource.GlobalDefault, before.Source);
        Assert.True(await EvaluateAsync(before.Policy, siteId, BookingRequest.FullDay(date)) is { IsAllowed: true });

        var form = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");
        Assert.Contains("data-testid=\"policy-inherits\"", form, StringComparison.Ordinal);
        Assert.Contains("data-testid=\"preview-slot\"", form, StringComparison.Ordinal);
        var post = await client.PostAsync($"/Admin/Policies/Site/{siteId}", form,
            [.. Fields(maxDaysAhead: "2", custom: true), ("RowVersion", "")]);

        Assert.Equal(HttpStatusCode.Redirect, post.Status);
        Assert.Equal($"/Admin/Policies/Site/{siteId}", post.Location);

        // After: the site's own policy rejects the same request and allows custom times.
        var after = await EffectiveAsync(siteId);
        Assert.Equal(PolicySource.SiteOverride, after.Source);
        var evaluation = await EvaluateAsync(after.Policy, siteId, BookingRequest.FullDay(date));
        Assert.True(evaluation.Has(PolicyViolationCode.TooFarAhead));
        Assert.True(after.Policy.IsSlotAllowed(BookingSlot.Custom));

        var audit = Assert.Single(await AuditAsync(after.Policy.Id));
        Assert.Equal(AuditActions.Created, audit.Action);
        Assert.Equal(siteId, audit.SiteId);
        Assert.Equal(admin, audit.Username);

        var page = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");
        Assert.Contains("data-testid=\"policy-remove\"", page, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SitePolicy_OtherSitesAdmin_IsForbidden()
    {
        var siteId = await NewSiteAsync();
        using var client = new PageClient(factory, SiteAdminAlpha);
        var tokenSource = await client.GetPageAsync($"/Admin/Policies/Site/{await AlphaIdAsync()}"); // a page with a form

        var (getStatus, _) = await client.GetAsync($"/Admin/Policies/Site/{siteId}");
        var save = await client.PostAsync($"/Admin/Policies/Site/{siteId}", tokenSource, [.. Fields(), ("RowVersion", "")]);
        var remove = await client.PostAsync($"/Admin/Policies/Site/{siteId}?handler=Remove", tokenSource, ("RowVersion", ""));

        Assert.Equal(HttpStatusCode.Forbidden, getStatus);
        Assert.Equal(HttpStatusCode.Forbidden, save.Status);
        Assert.Equal(HttpStatusCode.Forbidden, remove.Status);
        Assert.Equal(PolicySource.GlobalDefault, (await EffectiveAsync(siteId)).Source);
    }

    [Fact]
    public async Task SitePolicy_RegularUser_IsForbidden_AndUnknownSiteIsNotFound()
    {
        using var user = new PageClient(factory, User);
        using var admin = new PageClient(factory, GlobalAdmin);

        Assert.Equal(HttpStatusCode.Forbidden, (await user.GetAsync($"/Admin/Policies/Site/{await NewSiteAsync()}")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/Admin/Policies/Site/{Guid.NewGuid()}")).Status);
    }

    [Theory]
    [InlineData("17:00", "08:00", "12:00", false, "Workday end must be after workday start.")]
    [InlineData("08:00", "17:00", "18:00", false, "Half-day split must be between workday start and end.")]
    [InlineData("08:00", "17:00", "12:00", true, "At least one valid booking mode must be allowed.")]
    public async Task SitePolicy_RejectsInconsistentSettings(string start, string end, string split, bool noModes, string expectedError)
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");

        var fields = Fields(start: start, end: end, split: split).Where(f => !noModes || !f.Key.StartsWith("Input.Allow", StringComparison.Ordinal) || f.Key == "Input.AllowWeekends");
        var post = await client.PostAsync($"/Admin/Policies/Site/{siteId}", form, [.. fields, ("RowVersion", "")]);

        Assert.Equal(HttpStatusCode.OK, post.Status);
        Assert.Contains(expectedError, post.Html, StringComparison.Ordinal);
        Assert.Contains("field-validation-error", post.Html, StringComparison.Ordinal);
        Assert.Equal(PolicySource.GlobalDefault, (await EffectiveAsync(siteId)).Source);
    }

    [Fact]
    public async Task SitePolicy_WithStaleRowVersion_ShowsConflictAndKeepsNewerChange()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var initial = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");
        await client.PostAsync($"/Admin/Policies/Site/{siteId}", initial, [.. Fields(maxDaysAhead: "5"), ("RowVersion", "")]);

        var staleForm = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");
        var first = await client.PostAsync($"/Admin/Policies/Site/{siteId}", staleForm,
            [.. Fields(maxDaysAhead: "6"), ("RowVersion", PageClient.RowVersionIn(staleForm))]);
        var second = await client.PostAsync($"/Admin/Policies/Site/{siteId}", staleForm,
            [.. Fields(maxDaysAhead: "7"), ("RowVersion", PageClient.RowVersionIn(staleForm))]);

        Assert.Equal(HttpStatusCode.Redirect, first.Status);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Contains("Someone else changed this item", second.Html, StringComparison.Ordinal);
        Assert.Equal(6, (await EffectiveAsync(siteId)).Policy.MaxDaysAhead);
    }

    [Fact]
    public async Task SitePolicy_CreateWhileSomeoneElseCreatedOne_IsConflict()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}"); // rendered without a site policy
        await client.PostAsync($"/Admin/Policies/Site/{siteId}", form, [.. Fields(maxDaysAhead: "5"), ("RowVersion", "")]);

        var second = await client.PostAsync($"/Admin/Policies/Site/{siteId}", form, [.. Fields(maxDaysAhead: "9"), ("RowVersion", "")]);

        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.Contains("Someone else changed this item", second.Html, StringComparison.Ordinal);
        Assert.Equal(5, (await EffectiveAsync(siteId)).Policy.MaxDaysAhead);
    }

    [Fact]
    public async Task SitePolicy_Remove_DeletesOwnPolicy_AuditedAndFallsBackToGlobal()
    {
        var (siteId, admin) = await NewSiteWithAdminAsync();
        using var client = new PageClient(factory, admin);
        var form = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");
        await client.PostAsync($"/Admin/Policies/Site/{siteId}", form, [.. Fields(maxDaysAhead: "3"), ("RowVersion", "")]);
        var policyId = (await EffectiveAsync(siteId)).Policy.Id;

        var page = await client.GetPageAsync($"/Admin/Policies/Site/{siteId}");
        var remove = await client.PostAsync($"/Admin/Policies/Site/{siteId}?handler=Remove", page, ("RowVersion", PageClient.RowVersionIn(page)));

        Assert.Equal(HttpStatusCode.Redirect, remove.Status);
        Assert.Equal(PolicySource.GlobalDefault, (await EffectiveAsync(siteId)).Source);
        var audit = await AuditAsync(policyId);
        Assert.Equal([AuditActions.Created, AuditActions.Deleted], audit.Select(a => a.Action));
        Assert.All(audit, a => Assert.Equal(siteId, a.SiteId));
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    /// <summary>Policy form fields (all modes but custom on by default; unchecked boxes are simply omitted, as browsers do).</summary>
    private static (string Key, string Value)[] Fields(
        string start = "08:00", string end = "17:00", string split = "12:00", string maxDaysAhead = "14",
        bool custom = false, string cutoff = "")
    {
        var fields = new List<(string, string)>
        {
            ("Input.AllowFullDay", "true"),
            ("Input.AllowHalfDay", "true"),
            ("Input.WorkdayStart", start),
            ("Input.WorkdayEnd", end),
            ("Input.HalfDaySplit", split),
            ("Input.MaxDaysAhead", maxDaysAhead),
            ("Input.MaxDurationMinutes", ""),
            ("Input.MaxActiveBookings", "10"),
            ("Input.CancellationCutoffMinutes", cutoff),
        };
        if (custom)
        {
            fields.Add(("Input.AllowCustom", "true"));
        }

        return [.. fields];
    }

    private async Task<Guid> AlphaIdAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.Sites.Where(s => s.Code == "ALPHA").Select(s => s.Id).SingleAsync();
    }

    private async Task<Guid> NewSiteAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, deskCount: 0);
        await db.SaveChangesAsync();
        return site.Id;
    }

    /// <summary>A fresh site and a new user who is Site Admin of only that site.</summary>
    private async Task<(Guid SiteId, string AdminUsername)> NewSiteWithAdminAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, _) = TestData.AddSiteWithDesks(db, deskCount: 0);
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantSiteAdmin(user.Id, site.Id));
        await db.SaveChangesAsync();
        return (site.Id, user.DomainUsername);
    }

    private async Task<EffectivePolicy> EffectiveAsync(Guid siteId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IBookingPolicyResolver>().GetEffectivePolicyAsync(siteId);
    }

    private async Task<PolicyEvaluation> EvaluateAsync(BookingPolicy policy, Guid siteId, BookingRequest request)
    {
        var zone = await SiteZoneAsync(siteId);
        return policy.Evaluate(request, zone, DateTimeOffset.UtcNow, activeBookingsForUser: 0);
    }

    /// <summary>First Monday–Friday at least <paramref name="days"/> days after today (site local date).</summary>
    private async Task<DateOnly> WorkdayAtLeastDaysAheadAsync(Guid siteId, int days)
    {
        var zone = await SiteZoneAsync(siteId);
        var date = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).DateTime).AddDays(days);
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        return date;
    }

    private async Task<TimeZoneInfo> SiteZoneAsync(Guid siteId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return (await db.Sites.AsNoTracking().SingleAsync(s => s.Id == siteId)).GetTimeZone();
    }

    private async Task<BookingPolicySettings> GlobalSettingsAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return (await db.BookingPolicies.AsNoTracking().SingleAsync(p => p.SiteId == null)).Settings;
    }

    private async Task<Guid> GlobalIdAsync()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.BookingPolicies.Where(p => p.SiteId == null).Select(p => p.Id).SingleAsync();
    }

    /// <summary>Puts the shared seeded global default back (other tests rely on the seeded values).</summary>
    private async Task RestoreGlobalAsync(BookingPolicySettings settings)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var global = await db.BookingPolicies.SingleAsync(p => p.SiteId == null);
        global.Update(settings);
        await db.SaveChangesAsync();
    }

    private async Task<List<AuditEntry>> AuditAsync(Guid entityId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var id = entityId.ToString();
        return await db.AuditEntries.AsNoTracking().Where(e => e.EntityId == id).OrderBy(e => e.Id).ToListAsync();
    }
}
