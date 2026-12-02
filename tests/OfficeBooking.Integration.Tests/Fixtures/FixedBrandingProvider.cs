using OfficeBooking.Application.Common.Branding;

namespace OfficeBooking.Integration.Tests.Fixtures;

/// <summary>Returns fixed branding (for components tested without the database).</summary>
internal sealed class FixedBrandingProvider(AppBranding branding) : IBrandingProvider
{
    public Task<AppBranding> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(branding);

    public Task<BrandLogoContent?> GetLogoAsync(CancellationToken cancellationToken = default) => Task.FromResult<BrandLogoContent?>(null);

    public void Invalidate()
    {
    }
}
