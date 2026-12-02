using Microsoft.EntityFrameworkCore;
using OfficeBooking.Application.Common.Persistence;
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

namespace OfficeBooking.Infrastructure.Persistence;

/// <summary>
/// EF Core context. Shared, provider-neutral configuration lives in <c>Persistence/Configurations</c>;
/// provider-specific mapping is applied by the provider's model customizer (ADR-019).
/// </summary>
public sealed class AppDbContext(DbContextOptions<AppDbContext> options, IDbExceptionTranslator exceptionTranslator)
    : DbContext(options), IAppDbContext
{
    public DbSet<Site> Sites => Set<Site>();

    public DbSet<Building> Buildings => Set<Building>();

    public DbSet<Floor> Floors => Set<Floor>();

    public DbSet<Area> Areas => Set<Area>();

    public DbSet<Desk> Desks => Set<Desk>();

    public DbSet<FloorPlan> FloorPlans => Set<FloorPlan>();

    public DbSet<FloorPlanImage> FloorPlanImages => Set<FloorPlanImage>();

    public DbSet<FloorPlanDesk> FloorPlanDesks => Set<FloorPlanDesk>();

    public DbSet<FloorPlanArea> FloorPlanAreas => Set<FloorPlanArea>();

    public DbSet<EquipmentTag> EquipmentTags => Set<EquipmentTag>();

    public DbSet<DeskEquipment> DeskEquipment => Set<DeskEquipment>();

    public DbSet<User> Users => Set<User>();

    public DbSet<UserRoleAssignment> UserRoleAssignments => Set<UserRoleAssignment>();

    public DbSet<RoleGroupMapping> RoleGroupMappings => Set<RoleGroupMapping>();

    public DbSet<SiteAccessGrant> SiteAccessGrants => Set<SiteAccessGrant>();

    public DbSet<Team> Teams => Set<Team>();

    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();

    public DbSet<Booking> Bookings => Set<Booking>();

    public DbSet<BookingPolicy> BookingPolicies => Set<BookingPolicy>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<SystemLog> SystemLogs => Set<SystemLog>();

    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    public DbSet<BrandLogo> BrandLogos => Set<BrandLogo>();

    public DbSet<IntegrationOutboxMessage> OutboxMessages => Set<IntegrationOutboxMessage>();

    public DbSet<ReportSubscription> ReportSubscriptions => Set<ReportSubscription>();

    public DbSet<ReportMailDelivery> ReportMailDeliveries => Set<ReportMailDelivery>();

    public DbSet<HolidayCalendar> HolidayCalendars => Set<HolidayCalendar>();

    public DbSet<Holiday> Holidays => Set<Holiday>();

    public DbSet<SiteHolidayOptOut> SiteHolidayOptOuts => Set<SiteHolidayOptOut>();

    public DbSet<SiteClosureDay> SiteClosureDays => Set<SiteClosureDay>();

    public DbSet<HolidayReminderSubscription> HolidayReminderSubscriptions => Set<HolidayReminderSubscription>();

    public DbSet<HolidayReminderDelivery> HolidayReminderDeliveries => Set<HolidayReminderDelivery>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        try
        {
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && exceptionTranslator.Translate(ex) is { } translated)
        {
            throw translated;
        }
        catch (InvalidOperationException ex) when (TranslateTransient(ex) is { } translated)
        {
            throw translated;
        }
    }

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        try
        {
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex is not DbUpdateConcurrencyException && exceptionTranslator.Translate(ex) is { } translated)
        {
            throw translated;
        }
        catch (InvalidOperationException ex) when (TranslateTransient(ex) is { } translated)
        {
            throw translated;
        }
    }

    /// <summary>
    /// The execution strategy wraps errors it classifies as transient (e.g. a deadlock) in an
    /// <see cref="InvalidOperationException"/> around the <see cref="DbUpdateException"/>; translate those too.
    /// </summary>
    private Exception? TranslateTransient(InvalidOperationException exception) =>
        exception.InnerException is DbUpdateException inner and not DbUpdateConcurrencyException
            ? exceptionTranslator.Translate(inner)
            : null;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(AppDbContext).Assembly,
            type => type.Namespace == typeof(Configurations.SiteConfiguration).Namespace);
    }
}
