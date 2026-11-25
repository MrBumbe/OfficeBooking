using Microsoft.Extensions.DependencyInjection;
using OfficeBooking.Application.Admin;
using OfficeBooking.Application.Users;

namespace OfficeBooking.Application;

/// <summary>Registers application (use-case) services. Options are bound by the composition root.</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<IUserProvisioningService, UserProvisioningService>();
        services.AddScoped<IUserQueries, UserQueries>();
        services.AddScoped<IUserAccessResolver, UserAccessResolver>();
        services.AddScoped<IAdminOverviewQueries, AdminOverviewQueries>();
        return services;
    }
}
