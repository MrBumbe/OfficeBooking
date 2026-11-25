using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Infrastructure.Persistence;
using OfficeBooking.Integration.Tests.Fixtures;
using OfficeBooking.Web.Security;

namespace OfficeBooking.Integration.Tests.Persistence;

/// <summary>Audit trail (ADR-010, REQUIREMENTS "Audit trail"): desk and booking changes with user, time, old/new values.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AuditTrailTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task DeskCreated_WritesAllValuesAndSite()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 1);
        await db.SaveChangesAsync();

        var entry = Assert.Single(await EntriesFor(desks[0].Id));
        Assert.Equal(AuditActions.Created, entry.Action);
        Assert.Equal(nameof(Desk), entry.EntityType);
        Assert.Equal(site.Id, entry.SiteId);
        Assert.Equal(ICurrentActor.SystemName, entry.Username);
        Assert.Null(entry.UserId);
        Assert.Null(entry.OldValues);

        var values = Json(entry.NewValues);
        Assert.Equal("D01", values.GetProperty(nameof(Desk.Code)).GetString());
        Assert.Equal("Desk", values.GetProperty(nameof(Desk.ResourceType)).GetString()); // enums as text
        Assert.True(values.GetProperty(nameof(Desk.IsBookable)).GetBoolean());
        Assert.False(values.TryGetProperty(nameof(Desk.Id), out JsonElement _), "key is entity_id, not a value");
        Assert.False(values.TryGetProperty(nameof(Desk.CreatedAt), out JsonElement _), "stamps are not recorded");
    }

    [Fact]
    public async Task DeskModified_WritesChangedPropertiesOnly()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, area, desks) = TestData.AddSiteWithDesks(db, 1);
        await db.SaveChangesAsync();

        var desk = desks[0];
        desk.Update(area.Id, desk.Code, "Window seat", desk.ResourceType, 2);
        await db.SaveChangesAsync();

        var entry = (await EntriesFor(desk.Id)).Last();
        Assert.Equal(AuditActions.Modified, entry.Action);
        var oldValues = Json(entry.OldValues);
        var newValues = Json(entry.NewValues);
        Assert.Equal(JsonValueKind.Null, oldValues.GetProperty(nameof(Desk.Name)).ValueKind);
        Assert.Equal("Window seat", newValues.GetProperty(nameof(Desk.Name)).GetString());
        Assert.Equal(1, oldValues.GetProperty(nameof(Desk.Capacity)).GetInt32());
        Assert.Equal(2, newValues.GetProperty(nameof(Desk.Capacity)).GetInt32());
        Assert.Equal(
            [nameof(Desk.Capacity), nameof(Desk.Name)],
            newValues.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task DeskDeactivatedAndReactivated_UseDomainActions()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var desk = TestData.AddSiteWithDesks(db, 1).Desks[0];
        await db.SaveChangesAsync();

        desk.Deactivate(TestData.Now);
        await db.SaveChangesAsync();
        desk.Reactivate();
        await db.SaveChangesAsync();

        var entries = await EntriesFor(desk.Id);
        Assert.Equal([AuditActions.Created, AuditActions.Deactivated, AuditActions.Reactivated], entries.Select(e => e.Action));
        Assert.False(Json(entries[1].NewValues).GetProperty(nameof(Desk.IsActive)).GetBoolean());
    }

    [Fact]
    public async Task DeskDeleted_WritesOldValues()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (site, _, desks) = TestData.AddSiteWithDesks(db, 1);
        await db.SaveChangesAsync();

        db.Desks.Remove(desks[0]);
        await db.SaveChangesAsync();

        var entry = (await EntriesFor(desks[0].Id)).Last();
        Assert.Equal(AuditActions.Deleted, entry.Action);
        Assert.Equal(site.Id, entry.SiteId);
        Assert.Null(entry.NewValues);
        Assert.Equal("D01", Json(entry.OldValues).GetProperty(nameof(Desk.Code)).GetString());
    }

    [Fact]
    public async Task BookingCreatedRescheduledCancelled_AreAuditedWithSiteFromDesk()
    {
        Guid siteId;
        Guid bookingId;
        List<Desk> desks;
        Guid userId;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var created = TestData.AddSiteWithDesks(db, 2);
            desks = created.Desks;
            siteId = created.Site.Id;
            userId = TestData.AddUser(db).Id;
            await db.SaveChangesAsync();
        }

        // Fresh context: the desk is not tracked, so the site is looked up in the database.
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var booking = Booking.Create(desks[0].Id, userId, TestData.At(8), TestData.At(12), TestData.Now);
            db.Bookings.Add(booking);
            await db.SaveChangesAsync();
            bookingId = booking.Id;

            booking.Reschedule(desks[1].Id, TestData.At(9), TestData.At(13), TestData.Now);
            await db.SaveChangesAsync();

            booking.Cancel(userId, TestData.Now);
            await db.SaveChangesAsync();
        }

        var entries = await EntriesFor(bookingId);
        Assert.Equal(
            [AuditActions.Created, AuditActions.BookingRescheduled, AuditActions.BookingCancelled],
            entries.Select(e => e.Action));
        Assert.All(entries, e => Assert.Equal(siteId, e.SiteId));
        Assert.All(entries, e => Assert.Equal(nameof(Booking), e.EntityType));

        Assert.Equal("Active", Json(entries[0].NewValues).GetProperty(nameof(Booking.Status)).GetString());

        var rescheduledOld = Json(entries[1].OldValues);
        var rescheduledNew = Json(entries[1].NewValues);
        Assert.Equal(desks[0].Id, rescheduledOld.GetProperty(nameof(Booking.DeskId)).GetGuid());
        Assert.Equal(desks[1].Id, rescheduledNew.GetProperty(nameof(Booking.DeskId)).GetGuid());
        Assert.Equal(TestData.At(9), rescheduledNew.GetProperty(nameof(Booking.StartUtc)).GetDateTimeOffset());

        var cancelledOld = Json(entries[2].OldValues);
        var cancelledNew = Json(entries[2].NewValues);
        Assert.Equal("Active", cancelledOld.GetProperty(nameof(Booking.Status)).GetString());
        Assert.Equal("Cancelled", cancelledNew.GetProperty(nameof(Booking.Status)).GetString());
        Assert.Equal(userId, cancelledNew.GetProperty(nameof(Booking.CancelledByUserId)).GetGuid());
    }

    [Fact]
    public async Task FloorAndArea_SiteResolvedThroughHierarchy_TrackedAndFromDatabase()
    {
        Guid siteId;
        Guid floorId;
        {
            var (scope, db) = factory.CreateDbContext();
            await using var _ = scope;
            var (site, area, _) = TestData.AddSiteWithDesks(db, 0);
            siteId = site.Id;
            floorId = area.FloorId;
            await db.SaveChangesAsync();

            // Tracked parents (added in the same save above).
            Assert.Equal(siteId, (await EntriesFor(area.Id)).Single().SiteId);
            Assert.Equal(siteId, (await EntriesFor(floorId)).Single().SiteId);
        }

        // Parents only in the database; synchronous SaveChanges path.
        var (scope2, db2) = factory.CreateDbContext();
        await using var __ = scope2;
        var newArea = Area.Create(floorId, "Quiet zone");
        var building = await db2.Buildings.AsNoTracking().FirstAsync(b => b.SiteId == siteId);
        var newFloor = Floor.Create(building.Id, "Floor 2");
        db2.AddRange(newArea, newFloor);
        db2.SaveChanges();

        Assert.Equal(siteId, (await EntriesFor(newArea.Id)).Single().SiteId);
        Assert.Equal(siteId, (await EntriesFor(newFloor.Id)).Single().SiteId);
    }

    [Fact]
    public async Task GlobalEntity_HasNoSite_AndStringKeyIsEntityId()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var key = "Test:Audit" + TestData.UniqueSuffix();
        db.AppSettings.Add(AppSetting.Create(key, "42", null, TestData.Now));
        await db.SaveChangesAsync();

        var entry = Assert.Single(await EntriesFor(key));
        Assert.Null(entry.SiteId);
        Assert.Equal(nameof(AppSetting), entry.EntityType);
        Assert.Equal("42", Json(entry.NewValues).GetProperty(nameof(AppSetting.Value)).GetString());
    }

    [Fact]
    public async Task UpdateWithoutRealChanges_AndNonAuditedEntity_WriteNoEntries()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var site = TestData.AddSiteWithDesks(db, 0).Site;
        var user = TestData.AddUser(db);
        await db.SaveChangesAsync();

        db.Entry(site).State = EntityState.Modified; // every property marked modified, none changed
        await db.SaveChangesAsync();

        Assert.Single(await EntriesFor(site.Id));
        Assert.Empty(await EntriesFor(user.Id)); // User is not IAudited (ADR-018)
    }

    [Fact]
    public async Task FailedSave_WritesNoEntries_AndRetryDoesNotDuplicate()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 2);
        var alice = TestData.AddUser(db);
        var bob = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(12), TestData.Now));
        await db.SaveChangesAsync();

        var conflicting = Booking.Create(desks[0].Id, bob.Id, TestData.At(10), TestData.At(14), TestData.Now);
        db.Bookings.Add(conflicting);
        await Assert.ThrowsAsync<BookingConflictException>(() => db.SaveChangesAsync());
        Assert.DoesNotContain(db.ChangeTracker.Entries<AuditEntry>(), e => e.State == EntityState.Added);

        // Retry with the conflict fixed: exactly one entry for the booking.
        conflicting.Reschedule(desks[1].Id, TestData.At(10), TestData.At(14), TestData.Now);
        await db.SaveChangesAsync();

        var entry = Assert.Single(await EntriesFor(conflicting.Id));
        Assert.Equal(AuditActions.Created, entry.Action);
    }

    [Fact]
    public async Task SignedInRequest_RecordsUserAndCorrelationId()
    {
        var userId = Guid.CreateVersion7();
        await using var scope = factory.Services.CreateAsyncScope();
        var accessor = scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = new DefaultHttpContext
        {
            TraceIdentifier = "0HTEST:00000001",
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, "DOMAIN\\jdoe"), new Claim(AppClaimTypes.UserId, userId.ToString())],
                authenticationType: "Test")),
        };
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var desk = TestData.AddSiteWithDesks(db, 1).Desks[0];
            await db.SaveChangesAsync();

            var entry = Assert.Single(await EntriesFor(desk.Id));
            Assert.Equal("DOMAIN\\jdoe", entry.Username);
            Assert.Equal(userId, entry.UserId);
            Assert.Equal("0HTEST:00000001", entry.CorrelationId);
        }
        finally
        {
            accessor.HttpContext = null;
        }
    }

    private async Task<List<AuditEntry>> EntriesFor(Guid entityId) => await EntriesFor(entityId.ToString());

    private async Task<List<AuditEntry>> EntriesFor(string entityId)
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        return await db.AuditEntries.AsNoTracking().Where(e => e.EntityId == entityId).OrderBy(e => e.Id).ToListAsync();
    }

    private static JsonElement Json(string? json)
    {
        Assert.NotNull(json);
        return JsonDocument.Parse(json).RootElement;
    }
}
