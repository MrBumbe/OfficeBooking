using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OfficeBooking.Application.Common.Logging;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Common;

namespace OfficeBooking.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Writes an <see cref="AuditEntry"/> for every added, modified or deleted <see cref="IAudited"/> entity (ADR-010).
/// The entries are added to the same <see cref="AppDbContext"/> before EF saves, so they are committed in the same
/// transaction as the change – or not at all.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Created: all values in <c>new_values</c>; Deleted: all values in <c>old_values</c>; updates: changed properties only.</item>
/// <item>Not recorded: the key (it is <c>entity_id</c>), shadow properties (row version) and the created/modified stamps
/// (the entry itself carries timestamp and user). An update that changes nothing else writes no entry.</item>
/// <item>Domain-specific actions: <see cref="AuditActions.BookingCancelled"/>, <see cref="AuditActions.BookingRescheduled"/>,
/// <see cref="AuditActions.Deactivated"/>, <see cref="AuditActions.Reactivated"/>, <see cref="AuditActions.GuestAnonymized"/>
/// (the removed guest name/company are <b>not</b> copied into <c>old_values</c> – ADR-051).</item>
/// <item>The site is resolved through the location hierarchy (tracked entities first, then one query per level).</item>
/// </list>
/// </remarks>
public sealed class AuditSaveChangesInterceptor(IClock clock, ICurrentActor actor, ICorrelationContext correlation) : SaveChangesInterceptor
{
    private static readonly HashSet<string> StampProperties =
    [
        nameof(AuditableEntity.CreatedAt),
        nameof(AuditableEntity.CreatedBy),
        nameof(AuditableEntity.ModifiedAt),
        nameof(AuditableEntity.ModifiedBy),
    ];

    private static readonly HashSet<string> BookingScheduleProperties =
        [nameof(Booking.DeskId), nameof(Booking.StartUtc), nameof(Booking.EndUtc)];

    private static readonly string[] GuestProperties = [nameof(Booking.GuestName), nameof(Booking.GuestCompany)];

    private static readonly JsonSerializerOptions JsonOptions = new() { Converters = { new JsonStringEnumConverter() } };

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (eventData.Context is AppDbContext db && Capture(db) is { Count: > 0 } changes)
        {
            var sites = new AuditSiteResolver(db);
            sites.Collect(changes.Select(c => c.Entry));
            sites.Load(db);
            AddEntries(db, changes, sites);
        }

        return result;
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        if (eventData.Context is AppDbContext db && Capture(db) is { Count: > 0 } changes)
        {
            var sites = new AuditSiteResolver(db);
            sites.Collect(changes.Select(c => c.Entry));
            await sites.LoadAsync(db, cancellationToken).ConfigureAwait(false);
            AddEntries(db, changes, sites);
        }

        return result;
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        DiscardUnsavedEntries(eventData.Context);
    }

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        DiscardUnsavedEntries(eventData.Context);
        return Task.CompletedTask;
    }

    public override void SaveChangesCanceled(DbContextEventData eventData)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        DiscardUnsavedEntries(eventData.Context);
    }

    public override Task SaveChangesCanceledAsync(DbContextEventData eventData, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(eventData);
        DiscardUnsavedEntries(eventData.Context);
        return Task.CompletedTask;
    }

    /// <summary>
    /// A failed save leaves the audit entries it added in the change tracker; a retry of the same context would write
    /// them twice (plus fresh ones). Audit entries are only ever added by this interceptor, so all unsaved ones are ours.
    /// </summary>
    private static void DiscardUnsavedEntries(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        foreach (var entry in context.ChangeTracker.Entries<AuditEntry>().Where(e => e.State == EntityState.Added).ToList())
        {
            entry.State = EntityState.Detached;
        }
    }

    private static List<AuditedChange> Capture(DbContext db)
    {
        db.ChangeTracker.DetectChanges();

        var changes = new List<AuditedChange>();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.Entity is not IAudited || entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            // Partially audited entities: only modifications of the selected properties are recorded.
            var partial = entry.Entity as IPartiallyAudited;
            if (partial is not null && entry.State != EntityState.Modified)
            {
                continue;
            }

            var oldValues = new Dictionary<string, object?>(StringComparer.Ordinal);
            var newValues = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var property in entry.Properties.Where(p => IsRecorded(p.Metadata) && partial?.IsAuditedProperty(p.Metadata.Name) != false))
            {
                var name = property.Metadata.Name;
                switch (entry.State)
                {
                    case EntityState.Added:
                        newValues[name] = property.CurrentValue;
                        break;
                    case EntityState.Deleted:
                        oldValues[name] = property.OriginalValue;
                        break;
                    default:
                        if (property.IsModified && !Equals(property.OriginalValue, property.CurrentValue))
                        {
                            oldValues[name] = property.OriginalValue;
                            newValues[name] = property.CurrentValue;
                        }

                        break;
                }
            }

            if (entry.State == EntityState.Modified && newValues.Count == 0)
            {
                continue; // only stamps / unchanged values were marked modified
            }

            var action = ActionFor(entry, newValues);
            if (action == AuditActions.GuestAnonymized)
            {
                // The point of anonymising is to forget the name – a fresh audit row must not keep it for another period.
                foreach (var name in GuestProperties)
                {
                    oldValues.Remove(name);
                }
            }

            changes.Add(new AuditedChange(entry, action, oldValues, newValues));
        }

        return changes;
    }

    private void AddEntries(AppDbContext db, List<AuditedChange> changes, AuditSiteResolver sites)
    {
        var now = clock.UtcNow.ToUniversalTime();
        var userId = actor.UserId;
        var username = actor.Name;
        var correlationId = correlation.CorrelationId;

        db.AuditEntries.AddRange(changes.Select(change => new AuditEntry
        {
            Timestamp = now,
            UserId = userId,
            Username = username,
            EntityType = change.Entry.Metadata.ClrType.Name,
            EntityId = EntityId(change.Entry),
            Action = change.Action,
            OldValues = ToJson(change.OldValues),
            NewValues = ToJson(change.NewValues),
            SiteId = sites.Resolve(change.Entry),
            CorrelationId = correlationId,
        }));
    }

    private static string ActionFor(EntityEntry entry, Dictionary<string, object?> changed) => entry.State switch
    {
        EntityState.Added => AuditActions.Created,
        EntityState.Deleted => AuditActions.Deleted,
        _ => entry.Entity switch
        {
            Booking { IsGuestAnonymized: true } when changed.Keys.Any(GuestProperties.Contains) => AuditActions.GuestAnonymized,
            Booking { Status: BookingStatus.Cancelled } when changed.ContainsKey(nameof(Booking.Status)) => AuditActions.BookingCancelled,
            Booking when changed.Keys.Any(BookingScheduleProperties.Contains) => AuditActions.BookingRescheduled,
            ISoftDeletable soft when changed.ContainsKey(nameof(ISoftDeletable.IsActive)) =>
                soft.IsActive ? AuditActions.Reactivated : AuditActions.Deactivated,
            _ => AuditActions.Modified,
        },
    };

    private static bool IsRecorded(Microsoft.EntityFrameworkCore.Metadata.IProperty property) =>
        !property.IsShadowProperty() && !property.IsPrimaryKey() && !StampProperties.Contains(property.Name);

    private static string EntityId(EntityEntry entry)
    {
        var key = entry.Metadata.FindPrimaryKey()
            ?? throw new InvalidOperationException($"Audited entity {entry.Metadata.ClrType.Name} has no primary key.");
        return string.Join(
            ',',
            key.Properties.Select(p => Convert.ToString(entry.Property(p.Name).CurrentValue, CultureInfo.InvariantCulture)));
    }

    private static string? ToJson(Dictionary<string, object?> values) =>
        values.Count == 0 ? null : JsonSerializer.Serialize(values, JsonOptions);

    private sealed record AuditedChange(
        EntityEntry Entry,
        string Action,
        Dictionary<string, object?> OldValues,
        Dictionary<string, object?> NewValues);
}
