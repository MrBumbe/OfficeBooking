using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Domain.Users;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PersistenceMappingTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task DeskCode_DuplicateOnSameSite_ThrowsUniqueConstraintViolation()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, area, _) = TestData.AddSiteWithDesks(db, 1);
        await db.SaveChangesAsync();

        // Domain normalizes to upper case, so "d01" collides with "D01".
        db.Desks.Add(Desk.Create(site.Id, area.Id, "d01"));
        var ex = await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => db.SaveChangesAsync());

        Assert.Equal("ix_desks_site_id_code", ex.ConstraintName);
    }

    [Fact]
    public async Task DeskCode_SameCodeOnOtherSite_IsAllowed()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        TestData.AddSiteWithDesks(db, 1);
        TestData.AddSiteWithDesks(db, 1);

        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task ConcurrentUpdate_OfSameRow_ThrowsConcurrencyException()
    {
        Guid siteId;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            siteId = TestData.AddSiteWithDesks(db, 0).Site.Id;
            await db.SaveChangesAsync();
        }

        var (scope1, db1) = factory.CreateDbContext();
        var (scope2, db2) = factory.CreateDbContext();
        await using (scope1)
        await using (scope2)
        {
            var first = await db1.Sites.SingleAsync(s => s.Id == siteId);
            var second = await db2.Sites.SingleAsync(s => s.Id == siteId);

            first.Update("Renamed by first", first.Code, first.TimeZoneId, null);
            await db1.SaveChangesAsync();

            second.Update("Renamed by second", second.Code, second.TimeZoneId, null);
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db2.SaveChangesAsync());
        }
    }

    [Fact]
    public async Task AuditableEntity_IsStampedOnCreateAndModify()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var site = TestData.AddSiteWithDesks(db, 0).Site;
        await db.SaveChangesAsync();

        Assert.Equal(ICurrentActor.SystemName, site.CreatedBy);
        Assert.NotEqual(default, site.CreatedAt);
        Assert.Null(site.ModifiedAt);

        site.Update("Renamed", site.Code, site.TimeZoneId, "New address");
        await db.SaveChangesAsync();

        Assert.NotNull(site.ModifiedAt);
        Assert.Equal(ICurrentActor.SystemName, site.ModifiedBy);
    }

    [Fact]
    public async Task BookingPolicy_RoundTripsTimesDurationsAndModes()
    {
        Guid policyId;
        var settings = BookingPolicySettings.Default with
        {
            AllowedModes = BookingModes.FullDay | BookingModes.Custom,
            WorkdayStart = new TimeOnly(7, 30),
            WorkdayEnd = new TimeOnly(18, 15),
            HalfDaySplit = new TimeOnly(12, 45),
            MaxDuration = TimeSpan.FromHours(6.5),
            CancellationCutoff = TimeSpan.FromDays(2),
        };
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var site = TestData.AddSiteWithDesks(db, 0).Site;
            var policy = BookingPolicy.CreateForSite(site.Id, settings);
            db.BookingPolicies.Add(policy);
            await db.SaveChangesAsync();
            policyId = policy.Id;
        }

        var (readScope, readDb) = factory.CreateDbContext();
        await using var __ = readScope;
        var loaded = await readDb.BookingPolicies.AsNoTracking().SingleAsync(p => p.Id == policyId);

        Assert.Equal(settings, loaded.Settings);
    }

    [Fact]
    public async Task GlobalDefaultPolicy_SecondRow_IsRejected()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;

        // The seed already created the global default; NULLS NOT DISTINCT makes site_id NULL unique.
        db.BookingPolicies.Add(BookingPolicy.CreateGlobalDefault());

        var ex = await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => db.SaveChangesAsync());
        Assert.Equal("ix_booking_policies_site_id", ex.ConstraintName);
    }

    [Fact]
    public async Task GlobalAdminAssignment_Duplicate_IsRejected()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        db.UserRoleAssignments.Add(UserRoleAssignment.GrantGlobalAdmin(user.Id));
        await db.SaveChangesAsync();

        db.UserRoleAssignments.Add(UserRoleAssignment.GrantGlobalAdmin(user.Id));

        await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task AppSetting_KeyDifferingOnlyInCase_IsRejected()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var key = "Test:" + TestData.UniqueSuffix();
        db.AppSettings.Add(AppSetting.Create(key, "1", null, TestData.Now));
        await db.SaveChangesAsync();

        db.AppSettings.Add(AppSetting.Create(key.ToLowerInvariant(), "2", null, TestData.Now));

        var ex = await Assert.ThrowsAsync<UniqueConstraintViolationException>(() => db.SaveChangesAsync());
        Assert.Equal("ix_app_settings_normalized_key", ex.ConstraintName);
    }

    [Fact]
    public async Task User_LookupByNormalizedUsername_IsCaseInsensitive()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();

        var normalized = User.NormalizeUsername(user.DomainUsername.ToLowerInvariant());
        var found = await db.Users.SingleAsync(u => u.NormalizedDomainUsername == normalized);

        Assert.Equal(user.Id, found.Id);
    }

    [Fact]
    public async Task DeletingSite_WithBuildings_IsRestricted()
    {
        Guid siteId;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            siteId = TestData.AddSiteWithDesks(db, 0).Site.Id;
            await db.SaveChangesAsync();
        }

        // Fresh context: the buildings are not tracked, so only the database FK (ON DELETE RESTRICT) can stop it.
        var (deleteScope, deleteDb) = factory.CreateDbContext();
        await using var __ = deleteScope;
        deleteDb.Sites.Remove(await deleteDb.Sites.SingleAsync(s => s.Id == siteId));

        // Translated to the provider-neutral exception (T11) – the cause is still the FK violation.
        var ex = await Assert.ThrowsAsync<OfficeBooking.Application.Common.Persistence.ReferenceConstraintViolationException>(() => deleteDb.SaveChangesAsync());
        var dbError = Assert.IsType<DbUpdateException>(ex.InnerException);
        Assert.Equal("23503", Assert.IsType<Npgsql.PostgresException>(dbError.InnerException).SqlState);
    }
}
