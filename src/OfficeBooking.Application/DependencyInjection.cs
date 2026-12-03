using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Admin.Attendance;
using OfficeBooking.Application.Admin.Audit;
using OfficeBooking.Application.Admin.Bookings;
using OfficeBooking.Application.Admin.Dashboard;
using OfficeBooking.Application.Admin.Reports;
using OfficeBooking.Application.Admin.Logs;
using OfficeBooking.Application.Admin.Locations;
using OfficeBooking.Application.Admin.Policies;
using OfficeBooking.Application.Admin.Settings;
using OfficeBooking.Application.Admin.Teams;
using OfficeBooking.Application.Admin.Updates;
using OfficeBooking.Application.Admin.Users;
using OfficeBooking.Application.Bookings;
using OfficeBooking.Application.Common.Branding;
using OfficeBooking.Application.Common.Security;
using OfficeBooking.Application.Common.TimeZones;
using OfficeBooking.Application.Holidays;
using OfficeBooking.Application.Maintenance;
using OfficeBooking.Application.Policies;
using OfficeBooking.Application.Users;

namespace OfficeBooking.Application;

/// <summary>Registers application (use-case) services. Options are bound by the composition root.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IUserProvisioningService, UserProvisioningService>();
        services.AddScoped<IUserQueries, UserQueries>();
        services.AddScoped<IProfileService, ProfileService>();
        services.AddScoped<IUserAccessResolver, UserAccessResolver>();
        services.AddScoped<ITeamMembership, TeamMembership>();
        services.AddScoped<ITeamAdminService, TeamAdminService>();
        services.AddScoped<IAdminOverviewQueries, AdminOverviewQueries>();
        services.AddScoped<ILocationAdminService, LocationAdminService>();
        services.AddScoped<IFloorPlanAdminService, FloorPlanAdminService>();
        services.AddScoped<IEquipmentAdminService, EquipmentAdminService>();
        services.AddScoped<IPolicyAdminService, PolicyAdminService>();
        services.AddScoped<IUserAdminService, UserAdminService>();
        services.AddScoped<ISiteBookingAccessService, SiteBookingAccessService>();
        services.AddScoped<ISiteBookingsQueries, SiteBookingsQueries>();
        services.AddScoped<IDashboardQueries, DashboardQueries>();
        services.AddScoped<IAttendanceQueries, AttendanceQueries>();
        services.AddScoped<IMonthlyReportService, MonthlyReportService>();
        services.AddScoped<IReportSubscriptionService, ReportSubscriptionService>();
        services.AddScoped<IReportMailService, ReportMailService>();
        services.AddScoped<IEmailTestService, EmailTestService>();
        services.AddScoped<IUpdateStatusService, UpdateStatusService>();
        services.AddScoped<IAutomaticUpdateSwitchService, AutomaticUpdateSwitchService>();
        services.AddScoped<ISiteUsersQueries, SiteUsersQueries>();
        services.AddScoped<IBookingPolicyResolver, BookingPolicyResolver>();
        services.AddScoped<ISiteHolidays, SiteHolidays>();
        services.AddScoped<IHolidayCalendarAdminService, HolidayCalendarAdminService>();
        services.AddScoped<ISiteHolidayAdminService, SiteHolidayAdminService>();
        services.AddScoped<IHolidayReminderService, HolidayReminderService>();
        services.AddScoped<IHolidayBookingFlags, HolidayBookingFlags>();
        services.AddScoped<IBookingService, BookingService>();
        services.AddScoped<IDeskAvailabilityQueries, DeskAvailabilityQueries>();
        services.AddScoped<IMyBookingsQueries, MyBookingsQueries>();
        services.AddScoped<IBookingUserLookup, BookingUserLookup>();
        services.AddScoped<IColleagueFinder, ColleagueFinder>();
        services.AddScoped<IOccupancyQueries, OccupancyQueries>();
        services.AddScoped<IFloorPlanQueries, FloorPlanQueries>();
        services.AddScoped<ISystemLogQueries, SystemLogQueries>();
        services.AddScoped<IAuditQueries, AuditQueries>();
        services.AddScoped<ISystemSettingsService, SystemSettingsService>();
        services.AddScoped<IBrandingAdminService, BrandingAdminService>();
        services.AddSingleton<IBrandingProvider, BrandingProvider>();
        services.AddScoped<IRetentionCleanupService, RetentionCleanupService>();
        services.AddSingleton<ITimeZoneCatalog, TimeZoneCatalog>();
        services.TryAddSingleton<IUserAccessCache, NoUserAccessCache>(); // the web host registers the real cache first
        return services;
    }
}
