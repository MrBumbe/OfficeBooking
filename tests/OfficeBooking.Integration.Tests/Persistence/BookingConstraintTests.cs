using Microsoft.EntityFrameworkCore;
using Npgsql;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Integration.Tests.Fixtures;

namespace OfficeBooking.Integration.Tests.Persistence;

/// <summary>The database guarantees of ADR-004: no overlapping active bookings per desk or per user.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class BookingConstraintTests(PostgresWebApplicationFactory factory)
{
    [Fact]
    public async Task OverlappingBooking_SameDesk_FailsWith23P01_TranslatedToDeskConflict()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var alice = TestData.AddUser(db);
        var bob = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(12), TestData.Now));
        await db.SaveChangesAsync();

        db.Bookings.Add(Booking.Create(desks[0].Id, bob.Id, TestData.At(11), TestData.At(17), TestData.Now));
        var ex = await Assert.ThrowsAsync<BookingConflictException>(() => db.SaveChangesAsync());

        Assert.Equal(BookingConflictKind.Desk, ex.Kind);
        Assert.Equal("Booking.DeskConflict", ex.Code);
        var pg = Assert.IsType<PostgresException>(Assert.IsType<DbUpdateException>(ex.InnerException).InnerException);
        Assert.Equal(PostgresErrorCodes.ExclusionViolation, pg.SqlState);
        Assert.Equal("23P01", pg.SqlState);
    }

    [Fact]
    public async Task OverlappingBooking_SameUserDifferentDesk_TranslatedToUserConflict()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 2);
        var alice = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(17), TestData.Now));
        await db.SaveChangesAsync();

        db.Bookings.Add(Booking.Create(desks[1].Id, alice.Id, TestData.At(9), TestData.At(10), TestData.Now));
        var ex = await Assert.ThrowsAsync<BookingConflictException>(() => db.SaveChangesAsync());

        Assert.Equal(BookingConflictKind.User, ex.Kind);
    }

    [Fact]
    public async Task OverlappingInsert_ViaRawSql_IsRejectedByDatabase()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var alice = TestData.AddUser(db);
        var bob = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(17), TestData.Now));
        await db.SaveChangesAsync();

        // Bypasses EF and the application pre-check: the constraint alone must stop it.
        var start = TestData.At(10);
        var end = TestData.At(11);
        var ex = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO bookings (id, desk_id, user_id, start_utc, end_utc, status, created_at)
            VALUES ({Guid.CreateVersion7()}, {desks[0].Id}, {bob.Id}, {start}, {end}, 'Active', now())
            """));

        Assert.Equal("23P01", ex.SqlState);
    }

    [Fact]
    public async Task BackToBackBookings_SameDeskAndUser_AreAllowed()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var alice = TestData.AddUser(db);
        db.Bookings.Add(Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(12), TestData.Now));
        db.Bookings.Add(Booking.Create(desks[0].Id, alice.Id, TestData.At(12), TestData.At(17), TestData.Now));

        await db.SaveChangesAsync();

        Assert.Equal(2, await db.Bookings.CountAsync(b => b.DeskId == desks[0].Id));
    }

    [Fact]
    public async Task CancelledBooking_DoesNotBlockNewBookingForSameSlot()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var alice = TestData.AddUser(db);
        var bob = TestData.AddUser(db);
        var first = Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(17), TestData.Now);
        db.Bookings.Add(first);
        await db.SaveChangesAsync();

        first.Cancel(alice.Id, TestData.Now);
        await db.SaveChangesAsync();
        db.Bookings.Add(Booking.Create(desks[0].Id, bob.Id, TestData.At(8), TestData.At(17), TestData.Now));
        await db.SaveChangesAsync();

        var statuses = await db.Bookings.Where(b => b.DeskId == desks[0].Id).Select(b => b.Status).ToListAsync();
        Assert.Equivalent(new[] { BookingStatus.Cancelled, BookingStatus.Active }, statuses);
    }

    [Fact]
    public async Task Booking_StatusIsStoredAsText()
    {
        var (scope, db) = factory.CreateDbContext();
        await using var _ = scope;
        var (_, _, desks) = TestData.AddSiteWithDesks(db, 1);
        var alice = TestData.AddUser(db);
        var booking = Booking.Create(desks[0].Id, alice.Id, TestData.At(8), TestData.At(17), TestData.Now);
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();

        var status = await db.Database.SqlQuery<string>($"SELECT status AS \"Value\" FROM bookings WHERE id = {booking.Id}").SingleAsync();

        Assert.Equal("Active", status);
    }

    [Fact]
    public async Task CrosswiseConflictingInserts_Deadlock_TranslatedToTransientDatabaseException()
    {
        var (setupScope, setup) = factory.CreateDbContext();
        await using var _ = setupScope;
        var (_, _, desks) = TestData.AddSiteWithDesks(setup, 2);
        var users = Enumerable.Range(0, 4).Select(_ => TestData.AddUser(setup)).ToList();
        await setup.SaveChangesAsync();

        // T1 holds desk 0, T2 holds desk 1 (uncommitted); then each inserts a booking for the other's desk and waits for
        // the other transaction – PostgreSQL detects the cycle and aborts one of them with 40P01.
        var (scope1, db1) = factory.CreateDbContext();
        var (scope2, db2) = factory.CreateDbContext();
        await using var s1 = scope1;
        await using var s2 = scope2;
        await using var tx1 = await db1.Database.BeginTransactionAsync();
        await using var tx2 = await db2.Database.BeginTransactionAsync();
        db1.Bookings.Add(Booking.Create(desks[0].Id, users[0].Id, TestData.At(8), TestData.At(17), TestData.Now));
        await db1.SaveChangesAsync();
        db2.Bookings.Add(Booking.Create(desks[1].Id, users[1].Id, TestData.At(8), TestData.At(17), TestData.Now));
        await db2.SaveChangesAsync();

        db1.Bookings.Add(Booking.Create(desks[1].Id, users[2].Id, TestData.At(9), TestData.At(10), TestData.Now));
        db2.Bookings.Add(Booking.Create(desks[0].Id, users[3].Id, TestData.At(9), TestData.At(10), TestData.Now));
        var first = Task.Run(() => db1.SaveChangesAsync());
        await Task.Delay(200); // let T1 start waiting for T2
        var second = Task.Run(() => db2.SaveChangesAsync());

        // The victim fails first. EF saved inside a savepoint (explicit transaction), so only the savepoint is aborted –
        // the victim's first row still blocks the survivor until its transaction is rolled back.
        var victim = await Task.WhenAny(first, second);
        var deadlock = await Assert.ThrowsAsync<TransientDatabaseException>(() => victim);
        await (victim == first ? tx1 : tx2).RollbackAsync();
        await (victim == first ? second : first);

        Assert.Equal("deadlock", deadlock.Reason);
        Assert.Equal("40P01", Assert.IsType<PostgresException>(deadlock.InnerException?.InnerException).SqlState);
    }
}
