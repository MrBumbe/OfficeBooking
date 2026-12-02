using Microsoft.EntityFrameworkCore;
using OfficeBooking.Domain.Auditing;
using OfficeBooking.Domain.Bookings;
using OfficeBooking.Domain.Holidays;
using OfficeBooking.Domain.Integration;
using OfficeBooking.Domain.Locations;
using OfficeBooking.Domain.Logging;
using OfficeBooking.Domain.Policies;
using OfficeBooking.Domain.Reports;
using OfficeBooking.Domain.Settings;
using OfficeBooking.Domain.Users;

namespace OfficeBooking.Application.Common.Persistence;

/// <summary>
/// Data access for use-case services (ADR-002: no generic repository). Implemented by the Infrastructure
/// <c>AppDbContext</c>. Queries must stay provider-neutral (ADR-019): no <c>EF.Functions.*</c>, raw SQL or JSON operators.
/// </summary>
/// <remarks>
/// <see cref="SaveChangesAsync"/> translates database errors: overlapping active bookings →
/// <see cref="BookingConflictException"/>, unique index violations → <see cref="UniqueConstraintViolationException"/>, foreign key violations →
/// <see cref="ReferenceConstraintViolationException"/>,
/// stale row versions → <see cref="DbUpdateConcurrencyException"/>.
/// </remarks>
public interface IAppDbContext
{
    DbSet<Site> Sites { get; }

    DbSet<Building> Buildings { get; }

    DbSet<Floor> Floors { get; }

    DbSet<Area> Areas { get; }

    DbSet<Desk> Desks { get; }

    DbSet<FloorPlan> FloorPlans { get; }

    /// <summary>Image bytes – query only by id, never together with lists.</summary>
    DbSet<FloorPlanImage> FloorPlanImages { get; }

    DbSet<FloorPlanDesk> FloorPlanDesks { get; }

    DbSet<FloorPlanArea> FloorPlanAreas { get; }

    DbSet<EquipmentTag> EquipmentTags { get; }

    DbSet<DeskEquipment> DeskEquipment { get; }

    DbSet<User> Users { get; }

    DbSet<UserRoleAssignment> UserRoleAssignments { get; }

    DbSet<RoleGroupMapping> RoleGroupMappings { get; }

    DbSet<SiteAccessGrant> SiteAccessGrants { get; }

    DbSet<Team> Teams { get; }

    DbSet<TeamMember> TeamMembers { get; }

    DbSet<Booking> Bookings { get; }

    DbSet<BookingPolicy> BookingPolicies { get; }

    DbSet<AuditEntry> AuditEntries { get; }

    DbSet<SystemLog> SystemLogs { get; }

    DbSet<AppSetting> AppSettings { get; }

    /// <summary>The custom logo (T31) – at most one row; image bytes, so query by id only.</summary>
    DbSet<BrandLogo> BrandLogos { get; }

    DbSet<IntegrationOutboxMessage> OutboxMessages { get; }

    DbSet<ReportSubscription> ReportSubscriptions { get; }

    DbSet<ReportMailDelivery> ReportMailDeliveries { get; }

    DbSet<HolidayCalendar> HolidayCalendars { get; }

    DbSet<Holiday> Holidays { get; }

    DbSet<SiteHolidayOptOut> SiteHolidayOptOuts { get; }

    DbSet<SiteClosureDay> SiteClosureDays { get; }

    DbSet<HolidayReminderSubscription> HolidayReminderSubscriptions { get; }

    DbSet<HolidayReminderDelivery> HolidayReminderDeliveries { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
