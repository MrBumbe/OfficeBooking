using Microsoft.Net.Http.Headers;
using OfficeBooking.Application.Common.Branding;

namespace OfficeBooking.Web.Endpoints;

/// <summary>
/// Serves the custom logo (T31, ADR-061). Anonymous like the static assets: the header – with the logo – is also shown on
/// the friendly 401/403 pages. The URL carries the logo version, so a matching version is cached for a year; the bytes are
/// sent with the content type detected at upload and <c>nosniff</c>.
/// </summary>
public static class BrandingEndpoints
{
    public const string LogoPath = "/branding/logo";

    public static string LogoUrl(BrandLogoReference logo)
    {
        ArgumentNullException.ThrowIfNull(logo);
        return $"{LogoPath}?v={Uri.EscapeDataString(logo.Version)}";
    }

    public static WebApplication MapBrandingEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        app.MapGet(LogoPath, GetLogoAsync).AllowAnonymous();
        return app;
    }

    private static async Task<IResult> GetLogoAsync(string? v, HttpContext context, IBrandingProvider branding, CancellationToken cancellationToken)
    {
        var logo = await branding.GetLogoAsync(cancellationToken);
        if (logo is null)
        {
            return Results.NotFound();
        }

        var headers = context.Response.Headers;
        headers[HeaderNames.XContentTypeOptions] = "nosniff";
        headers[HeaderNames.ContentSecurityPolicy] = "default-src 'none'; sandbox";
        headers[HeaderNames.CacheControl] = string.Equals(v, BrandLogoReference.VersionOf(logo.Sha256), StringComparison.Ordinal)
            ? "public, max-age=31536000, immutable"
            : "no-cache";

        return Results.File(logo.Data, logo.ContentType, entityTag: new EntityTagHeaderValue($"\"{logo.Sha256}\""));
    }
}
