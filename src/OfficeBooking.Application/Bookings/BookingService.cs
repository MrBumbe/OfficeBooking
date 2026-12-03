using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Persistence;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Application.Policies;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;
using OfficeBooking.Domain.Policies;

namespace OfficeBooking.Application.Bookings;

/// <summary>
/// Booking commands (T14, ADR-033): create, cancel and reschedule desk bookings for the signed-in user, or – for Site
/// Managers / Site Admins of the desk's site and Global Admins – for other users.
/// </summary>
/// <remarks>
/// Every command validates against the site's effective booking policy (<see cref="IBookingPolicyResolver"/>), pre-checks
/// overlaps for a friendly message and relies on the database exclusion constraints for the guarantee: a race lost at the
/// database arrives as <see cref="BookingConflictException"/> and becomes <see cref="BookingOutcome.Conflict"/>. Create and
/// reschedule run in a transaction that first locks the desk and the user (<see cref="IBookingWriteLock"/>), so
/// concurrent requests for them queue instead of deadlocking. Site ids
/// used for authorization are read from the database. Each change also writes an outbox message (same transaction).
/// </remarks>
public interface IBookingService
{
    Task<BookingResult> CreateAsync(CreateBookingInput input, CancellationToken cancellationToken = default);

    /// <summary>Cancels a booking (owner within the cancellation cutoff, or a manager of its site).</summary>
    /// <param name="bookingId">Booking to cancel.</param>
    /// <param name="rowVersion">Row version the user saw; <c>null</c> = no check.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<BookingResult> CancelAsync(Guid bookingId, string? rowVersion = null, CancellationToken cancellationToken = default);

    /// <summary>Moves a booking to another slot and/or desk. The owner is subject to the cancellation cutoff.</summary>
    Task<BookingResult> RescheduleAsync(Guid bookingId, RescheduleBookingInput input, CancellationToken cancellationToken = default);
}

/// <inheritdoc cref="IBookingService"/>
public sealed partial class BookingService(
    IAppDbContext db,
    IAccessScope scope,
    ICurrentActor actor,
    IBookingPolicyResolver policies,
    IBookingWriteLock writeLock,
    ISiteHolidays holidays,
    IClock clock,
    ILogger<BookingService> logger) : IBookingService
{
    private const string Module = "Booking";
    private const string DeskNotFound = "The desk does not exist.";
    private const string BookingNotFound = "The booking does not exist.";
    private const string NotSignedIn = "Only signed-in users can book desks.";

    private const string NoSiteAccess = "You do not have access to book on this site.";

    /// <summary>Saves tried in total when the database aborts a save because of a concurrent transaction.</summary>
    private const int MaxSaveAttempts = 3;

    public async Task<BookingResult> CreateAsync(CreateBookingInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string action = "CreateBooking";
        using var _ = logger.BeginOperation(Module, action);

        if (actor.UserId is not { } actorId)
        {
            LogDenied(action, null);
            return BookingResult.Forbidden(NotSignedIn);
        }

        var desk = await LoadDeskAsync(input.DeskId, cancellationToken).ConfigureAwait(false);
        if (desk is null)
        {
            return BookingResult.NotFound(DeskNotFound);
        }

        using var __ = logger.BeginOperation(Module, action, desk.SiteId);
        var userId = input.ForUserId ?? actorId;
        var guest = input.Guest;
        var forSelf = userId == actorId && guest is null;

        // Guest bookings (ADR-048) and bookings for other users: only managers of the desk's site, and Group Managers for
        // their team members and as hosts of guests themselves (T27).
        if (!forSelf && !scope.CanBookFor(desk.SiteId, actorId, userId))
        {
            LogDenied(action, desk.SiteId);
            return BookingResult.Forbidden(
                scope.IsGroupManager(desk.SiteId) ? "You can only book for the members of your teams on this site."
                : guest is null ? "You can only book desks for yourself."
                : "Only managers of this site can book desks for guests.");
        }

        if (guest is not null && string.IsNullOrWhiteSpace(guest.Name))
        {
            LogInvalidState(action, "GuestName.Required");
            return BookingResult.InvalidState("Enter the guest's name.");
        }

        if (userId != actorId)
        {

            var targetUser = await db.Users.AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => new { u.IsActive })
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
            if (targetUser is null)
            {
                return BookingResult.NotFound("The user does not exist.");
            }

            if (!targetUser.IsActive)
            {
                LogUnavailable(action, "UserDeactivated");
                return BookingResult.Unavailable("The user is deactivated and cannot get new bookings.");
            }
        }

        if (forSelf && !SiteReach.CanReach(scope, desk.SiteId, desk.TimeZoneId, clock.UtcNow))
        {
            LogDenied(action, desk.SiteId);
            return BookingResult.Forbidden(NoSiteAccess);
        }

        if (!desk.CanBeBooked)
        {
            LogUnavailable(action, "DeskNotBookable");
            return BookingResult.Unavailable("This desk cannot be booked right now.");
        }

        // Desk + user lock: concurrent requests for the same desk or user queue here instead of deadlocking at the
        // exclusion constraints, and the active-booking count below is exact for this user. A guest booking is not
        // bound by the host's overlap rule or quota, so only the desk is locked.
        Guid[] lockKeys = guest is null ? [desk.Id, userId] : [desk.Id];
        await using var write = await writeLock.AcquireAsync(lockKeys, cancellationToken).ConfigureAwait(false);
        var now = clock.UtcNow;
        Guid? quotaUser = guest is null ? userId : null;
        var evaluated = await EvaluateAsync(desk, input.Request, quotaUser, null, now, action, cancellationToken).ConfigureAwait(false);
        if (evaluated.Failure is { } failure)
        {
            return failure;
        }

        var (startUtc, endUtc) = evaluated.Interval;
        if (forSelf && AccessEnded(desk, startUtc, action) is { } ended)
        {
            return ended;
        }

        var holidayName = await HolidayNameAsync(desk, input.Request.Date, cancellationToken).ConfigureAwait(false);
        if (holidayName is not null && !input.ConfirmHoliday)
        {
            return HolidayNotConfirmed(input.Request.Date, holidayName, action);
        }

        var overlap = await FindOverlapAsync(desk.Id, quotaUser, startUtc, endUtc, null, cancellationToken).ConfigureAwait(false);
        if (overlap is { } kind)
        {
            LogConflict(action, kind, "pre-check");
            return BookingResult.Conflict(kind, forSelf);
        }

        Booking booking;
        try
        {
            booking = guest is null
                ? Booking.Create(desk.Id, userId, startUtc, endUtc, now)
                : Booking.CreateForGuest(desk.Id, userId, guest.Name, guest.Company, startUtc, endUtc, now);
            booking.SetHolidayConfirmed(holidayName is not null, now);
        }
        catch (DomainValidationException ex)
        {
            // Guest name/company too long – the UI limits the fields, so this is a tampered or scripted request.
            LogInvalidState(action, ex.Code);
            return BookingResult.InvalidState(ex.Message);
        }

        db.Bookings.Add(booking);
        db.OutboxMessages.Add(BookingEvents.Create(BookingEvents.Created, booking, desk.SiteId, actorId, now));

        var saved = await SaveAsync(action, forSelf, cancellationToken).ConfigureAwait(false);
        if (saved is not null)
        {
            return saved;
        }

        await write.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogCreated(booking.Id, desk.Code, userId, booking.IsGuest, startUtc, endUtc);
        return BookingResult.Ok(Summarize(booking, desk));
    }

    public async Task<BookingResult> CancelAsync(Guid bookingId, string? rowVersion = null, CancellationToken cancellationToken = default)
    {
        const string action = "CancelBooking";
        using var _ = logger.BeginOperation(Module, action);

        var loaded = await LoadBookingAsync(bookingId, action, cancellationToken).ConfigureAwait(false);
        if (loaded.Failure is { } failure)
        {
            return failure;
        }

        var (booking, desk, role, actorId) = loaded.Value!;
        using var __ = logger.BeginOperation(Module, action, desk.SiteId);

        if (rowVersion is not null && !RowVersions.TrySetOriginal(db.Bookings.Entry(booking), rowVersion))
        {
            LogStale(action);
            return BookingResult.Concurrency();
        }

        var now = clock.UtcNow;
        if (CheckChangeable(booking, now, action, "cancelled") is { } notChangeable)
        {
            return notChangeable;
        }

        if (role == BookingActorRole.Owner)
        {
            var effective = await policies.GetEffectivePolicyAsync(desk.SiteId, cancellationToken).ConfigureAwait(false);
            var violations = effective.Policy.EvaluateCancellation(booking, now);
            if (violations.Count > 0)
            {
                LogPolicyRejected(action, string.Join(",", violations.Select(v => v.Code)));
                return BookingResult.PolicyViolation(violations);
            }
        }

        try
        {
            booking.Cancel(actorId, now);
        }
        catch (BusinessRuleException ex)
        {
            LogInvalidState(action, ex.Code);
            return BookingResult.InvalidState(ex.Message);
        }

        db.OutboxMessages.Add(BookingEvents.Create(BookingEvents.Cancelled, booking, desk.SiteId, actorId, now));
        var saved = await SaveAsync(action, forSelf: true, cancellationToken).ConfigureAwait(false);
        if (saved is not null)
        {
            return saved;
        }

        LogCancelled(booking.Id, desk.Code, booking.UserId, role);
        return BookingResult.Ok(Summarize(booking, desk));
    }

    public async Task<BookingResult> RescheduleAsync(Guid bookingId, RescheduleBookingInput input, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(input);
        const string action = "RescheduleBooking";
        using var _ = logger.BeginOperation(Module, action);

        var loaded = await LoadBookingAsync(bookingId, action, cancellationToken).ConfigureAwait(false);
        if (loaded.Failure is { } failure)
        {
            return failure;
        }

        var (booking, currentDesk, role, actorId) = loaded.Value!;
        var forSelf = booking.UserId == actorId;

        var desk = input.DeskId == currentDesk.Id
            ? currentDesk
            : await LoadDeskAsync(input.DeskId, cancellationToken).ConfigureAwait(false);
        if (desk is null)
        {
            return BookingResult.NotFound(DeskNotFound);
        }

        using var __ = logger.BeginOperation(Module, action, desk.SiteId);

        // A manager moving someone else's booking must also manage the target site; the owner may move it anywhere.
        if (!forSelf && !scope.CanManageBookingsOf(desk.SiteId, booking.UserId))
        {
            LogDenied(action, desk.SiteId);
            return BookingResult.Forbidden("You can only move this booking to desks on sites you manage.");
        }

        // The owner needs access to the target site (T17k) – also on the same site, the access may have ended meanwhile.
        if (forSelf && !SiteReach.CanReach(scope, desk.SiteId, desk.TimeZoneId, clock.UtcNow))
        {
            LogDenied(action, desk.SiteId);
            return BookingResult.Forbidden(NoSiteAccess);
        }

        if (input.RowVersion is not null && !RowVersions.TrySetOriginal(db.Bookings.Entry(booking), input.RowVersion))
        {
            LogStale(action);
            return BookingResult.Concurrency();
        }

        var now = clock.UtcNow;
        if (CheckChangeable(booking, now, action, "moved") is { } notChangeable)
        {
            return notChangeable;
        }

        if (!desk.CanBeBooked)
        {
            LogUnavailable(action, "DeskNotBookable");
            return BookingResult.Unavailable("This desk cannot be booked right now.");
        }

        if (role == BookingActorRole.Owner)
        {
            // Moving a booking gives up its slot like a cancellation does, so the cutoff of the current site applies.
            var currentPolicy = await policies.GetEffectivePolicyAsync(currentDesk.SiteId, cancellationToken).ConfigureAwait(false);
            var cutoff = currentPolicy.Policy.EvaluateCancellation(booking, now);
            if (cutoff.Count > 0)
            {
                LogPolicyRejected(action, string.Join(",", cutoff.Select(v => v.Code)));
                return BookingResult.PolicyViolation(cutoff);
            }
        }

        Guid? quotaUser = booking.IsGuest ? null : booking.UserId;
        Guid[] lockKeys = booking.IsGuest ? [desk.Id] : [desk.Id, booking.UserId];
        await using var write = await writeLock.AcquireAsync(lockKeys, cancellationToken).ConfigureAwait(false);
        var evaluated = await EvaluateAsync(desk, input.Request, quotaUser, booking.Id, now, action, cancellationToken).ConfigureAwait(false);
        if (evaluated.Failure is { } policyFailure)
        {
            return policyFailure;
        }

        var (startUtc, endUtc) = evaluated.Interval;
        if (forSelf && AccessEnded(desk, startUtc, action) is { } ended)
        {
            return ended;
        }

        // A booking that already is on the holiday (at the same site) was confirmed when it was made.
        var zone = TimeZoneInfo.FindSystemTimeZoneById(desk.TimeZoneId);
        var sameDay = currentDesk.SiteId == desk.SiteId && SiteReach.DayOf(booking.StartUtc, zone) == input.Request.Date;
        var holidayName = sameDay ? null : await HolidayNameAsync(desk, input.Request.Date, cancellationToken).ConfigureAwait(false);
        if (holidayName is not null && !input.ConfirmHoliday)
        {
            return HolidayNotConfirmed(input.Request.Date, holidayName, action);
        }

        var overlap = await FindOverlapAsync(desk.Id, quotaUser, startUtc, endUtc, booking.Id, cancellationToken).ConfigureAwait(false);
        if (overlap is { } kind)
        {
            LogConflict(action, kind, "pre-check");
            return BookingResult.Conflict(kind, forSelf);
        }

        try
        {
            booking.Reschedule(desk.Id, startUtc, endUtc, now);
            if (!sameDay)
            {
                // On another day the confirmation is the one given now (T34); on the same day it is kept as it was.
                booking.SetHolidayConfirmed(holidayName is not null, now);
            }
        }
        catch (BusinessRuleException ex)
        {
            LogInvalidState(action, ex.Code);
            return BookingResult.InvalidState(ex.Message);
        }

        db.OutboxMessages.Add(BookingEvents.Create(BookingEvents.Rescheduled, booking, desk.SiteId, actorId, now));
        var saved = await SaveAsync(action, forSelf, cancellationToken).ConfigureAwait(false);
        if (saved is not null)
        {
            return saved;
        }

        await write.CommitAsync(cancellationToken).ConfigureAwait(false);
        LogRescheduled(booking.Id, desk.Code, booking.UserId, startUtc, endUtc);
        return BookingResult.Ok(Summarize(booking, desk));
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    /// <summary>A failure when the booking's site-local day lies after the user's last day of access (T17k).</summary>
    private BookingResult? AccessEnded(DeskInfo desk, DateTimeOffset startUtc, string action)
    {
        var day = SiteReach.DayOf(startUtc, TimeZoneInfo.FindSystemTimeZoneById(desk.TimeZoneId));
        if (SiteReach.AccessEndedViolation(scope, desk.SiteId, day) is not { } violation)
        {
            return null;
        }

        LogPolicyRejected(action, violation.Code.ToString());
        return BookingResult.PolicyViolation([violation]);
    }

    /// <summary>
    /// The name of the public holiday or closure day of the desk's site on <paramref name="date"/> (T33, ADR-063), or
    /// <c>null</c> on an ordinary day.
    /// </summary>
    private async Task<string?> HolidayNameAsync(DeskInfo desk, DateOnly date, CancellationToken cancellationToken)
    {
        var found = await holidays.GetAsync(desk.SiteId, date, date, cancellationToken).ConfigureAwait(false);
        return found.GetValueOrDefault(date);
    }

    /// <summary>The day is a holiday and the booker has not confirmed it – the caller asks and repeats with the confirmation.</summary>
    private BookingResult HolidayNotConfirmed(DateOnly date, string name, string action)
    {
        LogHolidayNotConfirmed(action, date);
        return BookingResult.HolidayNotConfirmed(date, name);
    }

    /// <summary>
    /// Desk with its site's time zone and whether it can be booked: the desk is active and bookable and every location
    /// above it (area, floor, building, site) is active.
    /// </summary>
    private Task<DeskInfo?> LoadDeskAsync(Guid deskId, CancellationToken cancellationToken) =>
        (from d in db.Desks.AsNoTracking()
         join a in db.Areas on d.AreaId equals a.Id
         join f in db.Floors on a.FloorId equals f.Id
         join b in db.Buildings on f.BuildingId equals b.Id
         join s in db.Sites on d.SiteId equals s.Id
         where d.Id == deskId
         select new DeskInfo(
             d.Id,
             d.Code,
             d.SiteId,
             s.TimeZoneId,
             d.IsActive && d.IsBookable && a.IsActive && f.IsActive && b.IsActive && s.IsActive))
        .FirstOrDefaultAsync(cancellationToken);

    /// <summary>Loads a booking (tracked) with its desk and decides the actor's role; a failure result otherwise.</summary>
    private async Task<(LoadedBooking? Value, BookingResult? Failure)> LoadBookingAsync(
        Guid bookingId, string action, CancellationToken cancellationToken)
    {
        if (actor.UserId is not { } actorId)
        {
            LogDenied(action, null);
            return (null, BookingResult.Forbidden(NotSignedIn));
        }

        var booking = await db.Bookings.FirstOrDefaultAsync(b => b.Id == bookingId, cancellationToken).ConfigureAwait(false);
        var desk = booking is null ? null : await LoadDeskAsync(booking.DeskId, cancellationToken).ConfigureAwait(false);
        if (booking is null || desk is null)
        {
            return (null, BookingResult.NotFound(BookingNotFound));
        }

        var role = BookingAccess.RoleFor(scope, actorId, booking.UserId, desk.SiteId);
        if (role == BookingActorRole.None)
        {
            LogDenied(action, desk.SiteId);
            return (null, BookingResult.Forbidden("You can only change your own bookings."));
        }

        return (new LoadedBooking(booking, desk, role, actorId), null);
    }

    /// <summary>
    /// Only active bookings that have not ended can be changed (the domain enforces it too); checked before the policy so
    /// the user gets the real reason.
    /// </summary>
    private BookingResult? CheckChangeable(Booking booking, DateTimeOffset now, string action, string verb)
    {
        if (booking.Status != BookingStatus.Active)
        {
            LogInvalidState(action, "Booking.NotActive");
            return BookingResult.InvalidState($"The booking is {booking.Status.ToString().ToLowerInvariant()} and cannot be {verb}.");
        }

        if (booking.EndUtc <= now)
        {
            LogInvalidState(action, "Booking.Ended");
            return BookingResult.InvalidState($"The booking has ended and cannot be {verb}.");
        }

        return null;
    }

    /// <summary>Runs the site's effective policy for <paramref name="request"/>; the UTC interval or a failure result.</summary>
    private async Task<((DateTimeOffset Start, DateTimeOffset End) Interval, BookingResult? Failure)> EvaluateAsync(
        DeskInfo desk, BookingRequest request, Guid? quotaUserId, Guid? excludeBookingId, DateTimeOffset now, string action,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        // Guest bookings neither count towards the host's quota nor are limited by it (ADR-048): quotaUserId = null.
        var effective = await policies.GetEffectivePolicyAsync(desk.SiteId, cancellationToken).ConfigureAwait(false);
        var activeOnSite = quotaUserId is { } userId
            ? await db.Bookings.AsNoTracking()
                .Where(b => b.UserId == userId && b.GuestName == null && b.Status == BookingStatus.Active && b.EndUtc > now)
                .Where(b => excludeBookingId == null || b.Id != excludeBookingId)
                .Where(b => db.Desks.Any(d => d.Id == b.DeskId && d.SiteId == desk.SiteId))
                .CountAsync(cancellationToken)
                .ConfigureAwait(false)
            : 0;

        var evaluation = effective.Policy.Evaluate(request, TimeZoneInfo.FindSystemTimeZoneById(desk.TimeZoneId), now, activeOnSite);
        if (!evaluation.IsAllowed)
        {
            LogPolicyRejected(action, string.Join(",", evaluation.Violations.Select(v => v.Code)));
            return (default, BookingResult.PolicyViolation(evaluation.Violations));
        }

        return ((evaluation.StartUtc!.Value, evaluation.EndUtc!.Value), null);
    }

    /// <summary>
    /// Application pre-check (friendly message); the exclusion constraints are the guarantee. The user check covers only
    /// the user's own (non-guest) bookings and is skipped for a guest booking (<paramref name="userId"/> = <c>null</c>).
    /// </summary>
    private async Task<BookingConflictKind?> FindOverlapAsync(
        Guid deskId, Guid? userId, DateTimeOffset startUtc, DateTimeOffset endUtc, Guid? excludeBookingId, CancellationToken cancellationToken)
    {
        var overlapping = db.Bookings.AsNoTracking()
            .Where(b => b.Status == BookingStatus.Active && b.StartUtc < endUtc && startUtc < b.EndUtc)
            .Where(b => excludeBookingId == null || b.Id != excludeBookingId);

        if (await overlapping.AnyAsync(b => b.DeskId == deskId, cancellationToken).ConfigureAwait(false))
        {
            return BookingConflictKind.Desk;
        }

        return userId is not null
               && await overlapping.AnyAsync(b => b.UserId == userId && b.GuestName == null, cancellationToken).ConfigureAwait(false)
            ? BookingConflictKind.User
            : null;
    }

    /// <summary>Saves; <c>null</c> on success, otherwise the failure result (race lost at the database, stale version).</summary>
    /// <remarks>
    /// Two conflicting inserts at the same moment can make PostgreSQL abort one with a deadlock instead of the exclusion
    /// violation; nothing was saved, so the save is retried and then reports the ordinary conflict.
    /// </remarks>
    private async Task<BookingResult?> SaveAsync(string action, bool forSelf, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }
            catch (TransientDatabaseException ex) when (attempt < MaxSaveAttempts)
            {
                LogTransientRetry(action, ex.Reason, attempt);
            }
            catch (BookingConflictException ex)
            {
                LogConflict(action, ex.Kind, "database");
                return BookingResult.Conflict(ex.Kind, forSelf);
            }
            catch (DbUpdateConcurrencyException)
            {
                LogStale(action);
                return BookingResult.Concurrency();
            }
        }
    }

    private BookingSummary Summarize(Booking booking, DeskInfo desk)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(desk.TimeZoneId);
        return new BookingSummary(
            booking.Id,
            desk.Id,
            desk.Code,
            desk.SiteId,
            desk.TimeZoneId,
            booking.UserId,
            booking.StartUtc,
            booking.EndUtc,
            TimeZoneInfo.ConvertTime(booking.StartUtc, zone).DateTime,
            TimeZoneInfo.ConvertTime(booking.EndUtc, zone).DateTime,
            booking.Status,
            RowVersions.Get(db.Bookings.Entry(booking)),
            booking.GuestName);
    }

    private sealed record DeskInfo(Guid Id, string Code, Guid SiteId, string TimeZoneId, bool CanBeBooked);

    private sealed record LoadedBooking(Booking Booking, DeskInfo Desk, BookingActorRole Role, Guid ActorId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking {BookingId} created: desk {DeskCode} for user {BookingUserId} (guest: {IsGuest}), {StartUtc:o} – {EndUtc:o}")]
    private partial void LogCreated(Guid bookingId, string deskCode, Guid bookingUserId, bool isGuest, DateTimeOffset startUtc, DateTimeOffset endUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking {BookingId} on desk {DeskCode} of user {BookingUserId} cancelled (as {ActorRole})")]
    private partial void LogCancelled(Guid bookingId, string deskCode, Guid bookingUserId, BookingActorRole actorRole);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking {BookingId} of user {BookingUserId} moved to desk {DeskCode}, {StartUtc:o} – {EndUtc:o}")]
    private partial void LogRescheduled(Guid bookingId, string deskCode, Guid bookingUserId, DateTimeOffset startUtc, DateTimeOffset endUtc);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking action {BookingAction} denied for site {TargetSiteId}: not the owner and not a manager of the site")]
    private partial void LogDenied(string bookingAction, Guid? targetSiteId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking action {BookingAction} rejected: {Reason}")]
    private partial void LogUnavailable(string bookingAction, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking action {BookingAction} rejected by the booking policy: {ViolationCodes}")]
    private partial void LogPolicyRejected(string bookingAction, string violationCodes);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking action {BookingAction} needs a confirmation: {Date} is a holiday of the site")]
    private partial void LogHolidayNotConfirmed(string bookingAction, DateOnly date);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking action {BookingAction} rejected: {ConflictKind} already booked (detected by {DetectedBy})")]
    private partial void LogConflict(string bookingAction, BookingConflictKind conflictKind, string detectedBy);

    [LoggerMessage(Level = LogLevel.Information, Message = "Booking action {BookingAction} aborted by the database ({Reason}) on attempt {Attempt} – retrying")]
    private partial void LogTransientRetry(string bookingAction, string? reason, int attempt);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking action {BookingAction} rejected: changed by someone else")]
    private partial void LogStale(string bookingAction);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Booking action {BookingAction} rejected: {ErrorCode}")]
    private partial void LogInvalidState(string bookingAction, string errorCode);
}
